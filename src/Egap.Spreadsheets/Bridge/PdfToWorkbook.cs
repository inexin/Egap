using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

using Egami.Ocr;
using Egami.Pixels;

using Egap.Documents;
using Egap.Documents.Pdf;
using Egap.Pdf;
using Egap.Pdf.Ocr;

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

    /// <summary>
    /// Points a character of column width prints as: Excel prints a column in its normal font's digit width at 600 dpi,
    /// 47 dots for Calibri 11 (against 7 pixels on screen), so a sheet prints at the page's size.
    /// </summary>
    private const double PointsPerCharacter = 47 * 72.0 / 600;

    /// <summary>
    /// What a row's height is set larger by so it prints as high as it stood: Excel prints a pixel of row in 121/20 dots at
    /// 600 dpi for Calibri 11, not 6.25, so a 15-point row prints 14.52 points.
    /// </summary>
    private const double RowScale = 600.0 / 96 / (121.0 / 20);

    public static Workbook Convert(PdfDocument pdf, PdfToWorkbookOptions? options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        options ??= PdfToWorkbookOptions.Default;
        IReadOnlyList<int> indices = Indices(pdf, options);
        (List<PageDraft> drafts, _) = PdfLayoutAnalyzer.Drafts(pdf, indices, options.Analysis, cancellationToken);
        return Build(pdf, drafts, options, new WarningCollector(), cancellationToken);
    }

    /// <summary>As <see cref="Convert"/>, with scanned pages read by the options' OCR engine first when one is set.</summary>
    public static async Task<Workbook> ConvertAsync(PdfDocument pdf, PdfToWorkbookOptions? options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        options ??= PdfToWorkbookOptions.Default;
        IReadOnlyList<int> indices = Indices(pdf, options);
        (List<PageDraft> drafts, _) = PdfLayoutAnalyzer.Drafts(pdf, indices, options.Analysis, cancellationToken);
        WarningCollector warnings = new();
        if (options.OcrEngine is IOcrEngine engine)
        {
            using ScanOcr? read = await ScanOcr.ReadAsync(pdf, drafts, indices, options.Analysis, engine, options.Ocr, cancellationToken).ConfigureAwait(false);
            if (read is not null)
            {
                foreach (PdfOcrPageReport failed in read.Failed)
                {
                    warnings.Add(ConversionWarningKind.LayoutApproximated, $"OCR failed on page {failed.PageIndex + 1}: {failed.Message}");
                }

                return Build(read.Document, read.Drafts, options, warnings, cancellationToken);
            }
        }

        return Build(pdf, drafts, options, warnings, cancellationToken);
    }

    /// <summary>The pages to read, each once, where it first comes: each sheet is one page and has its own name.</summary>
    private static IReadOnlyList<int> Indices(PdfDocument pdf, PdfToWorkbookOptions options)
    {
        return options.Pages is { } pages ? [.. pages.Resolve(pdf.Pages.Count).Distinct()] : [.. Enumerable.Range(0, pdf.Pages.Count)];
    }

    private static Workbook Build(PdfDocument pdf, List<PageDraft> drafts, PdfToWorkbookOptions options, WarningCollector warnings, CancellationToken cancellationToken)
    {
        Workbook book = Workbook.CreateEmpty();
        StyleBudget budget = new();
        List<PageScene> scenes = [.. drafts.Select(d => d.Scene)];
        PdfValues? values = options.DetectTypes
            ? PdfValues.For(scenes.SelectMany(Texts), options.Culture, options.DecimalSeparator, options.ThousandsSeparator, book)
            : null;

        if (options.Layout == PdfSheetLayout.SheetPerTable)
        {
            book = TableImporter.FromLayouts(drafts.Select(d => PdfLayoutAnalyzer.Publish(pdf.Pages[d.Content.Index], d)),
                new TableImportOptions { DetectTypes = options.DetectTypes }, values);
        }
        else if (options.Layout == PdfSheetLayout.OneSheet)
        {
            if (scenes.Count > 0)
            {
                new SheetBuilder(book.Worksheets.Add("Document"), pdf, scenes, values, warnings, options.FigureResolution, budget).Build();
            }
        }
        else
        {
            foreach (PageScene scene in scenes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                new SheetBuilder(book.Worksheets.Add($"Page {scene.Index + 1}"), pdf, [scene], values, warnings, options.FigureResolution, budget).Build();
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
    internal static List<List<PageWord>> Pieces(PageLine line) => Pieces(line, []);

    /// <summary>
    /// A line's words split where the gap between two is wider than its size, or where an upright rule of
    /// <paramref name="uprights"/> (sorted by where they stand) runs between them through the line: cells of a ruled grid.
    /// </summary>
    internal static List<List<PageWord>> Pieces(PageLine line, List<SceneRule> uprights)
    {

        List<List<PageWord>> pieces = [[]];
        double gap = Math.Max(line.Size * 1.2, 6);
        for (int i = 0; i < line.Words.Count; i++)
        {
            PageWord word = line.Words[i];
            if (i > 0 && line.IsHorizontal && (word.Box.Left - line.Words[i - 1].Box.Right > gap || Ruled(line.Words[i - 1].Box, word.Box, uprights)))
            {
                pieces.Add([]);
            }

            pieces[^1].Add(word);
        }

        return pieces;
    }

    /// <summary>Whether an upright rule stands between two words of a line, from above their middle to below it.</summary>
    private static bool Ruled(PageBox before, PageBox after, List<SceneRule> uprights)
    {
        if (uprights.Count == 0 || after.Left <= before.Right)
        {
            return false;
        }

        double middle = (before.CenterY + after.CenterY) / 2;
        int lo = 0, hi = uprights.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (uprights[mid].At < before.Right - 0.3)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        for (int i = lo; i < uprights.Count && uprights[i].At <= after.Left + 0.3; i++)
        {
            if (uprights[i].From <= middle && uprights[i].To >= middle)
            {
                return true;
            }
        }

        return false;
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

        /// <summary>The box a table cell's text sits in: the cell's, or the rules around it when the cell is only its text.</summary>
        public PageBox Frame { get; init; }

        public SceneAlignment Alignment { get; set; }

        public bool RightAligned { get; set; }

        public int Row { get; set; }

        public int Column { get; set; }

        public int LastRow { get; set; }

        public int LastColumn { get; set; }
    }

    /// <summary>A row of the sheet: where it starts and ends on its page, in sheet order.</summary>
    private sealed record RowBand(int Page, double Top, double Bottom);

    /// <summary>A picture to put over the cells: a figure, or the scan a page is (no figure).</summary>
    private sealed record Picture(int Page, PageScene Scene, PageBox Box, FigureDraft? Figure);

    /// <summary>Builds one sheet from one page or, stacked, several.</summary>
    /// <summary>
    /// How much of a workbook the pages' fills and borders may style, so that a page of very many rows and columns cannot
    /// make a cell of every crossing: the cells styled, and the cells looked at on the way, over all sheets.
    /// </summary>
    private sealed class StyleBudget
    {
        public int Cells { get; set; } = 1_000_000;

        public long Visits { get; set; } = 16_000_000;

        public bool Warned { get; set; }
    }

    private sealed class SheetBuilder(Worksheet sheet, PdfDocument pdf, List<PageScene> scenes, PdfValues? values, WarningCollector warnings, double dpi, StyleBudget budget)
    {
        /// <summary>How far, in points, a rule may stand above a row's top and still be its top border.</summary>
        private const double RuleTolerance = 2;

        /// <summary>How far in from a cell's left edge a spreadsheet draws left-aligned text, in points (two pixels).</summary>
        private const double CellPadding = 1.5;

        private readonly List<Piece> pieces = [];
        private readonly List<RowBand> rows = [];
        private readonly List<Picture> pictures = [];
        private readonly List<double> heights = [];
        private readonly List<double> widths = [];
        private readonly HashSet<int> numberColumns = [];
        private readonly Dictionary<PageScene, List<SceneRule>> uprights = new(ReferenceEqualityComparer.Instance);
        private readonly List<Piece> dashes = [];
        private readonly Dictionary<TableDraft, (List<double> Lefts, double Right)> columnsOf = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<CellDraft, List<List<List<PageWord>>>?> splits = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<PageScene, List<(PageLine Line, List<List<PageWord>> Pieces)>> loosePieces = new(ReferenceEqualityComparer.Instance);
        private List<double> edges = [];

        public void Build()
        {
            Edges();
            for (int page = 0; page < scenes.Count; page++)
            {
                PlacePage(page, scenes[page]);
                Warn(scenes[page]);
            }




            DropEmptyColumns();
            Write();
            HeaderFooter();
            Paper();
        }

        /// <summary>
        /// The sheet prints as its first page stood: on the page's paper and in its orientation, with margins to where its first
        /// column and row start and its header and footer stood, and, for a sheet of one page, scaled down only when it would
        /// not fit on one printed page.
        /// </summary>
        private void Paper()
        {
            PageScene first = scenes[0];
            PageSetup setup = sheet.PageSetup;
            double width = first.Width, height = first.Height;
            setup.Orientation = width > height ? PrintOrientation.Landscape : PrintOrientation.Portrait;
            setup.PaperSize = PaperOf(Math.Min(width, height), Math.Max(width, height));
            if (edges.Count > 0 && widths.Count > 0)
            {
                setup.LeftMargin = Math.Max(0, edges[0] - CellPadding) / 72;
                setup.RightMargin = Math.Clamp((width - Right(Math.Min(edges.Count, widths.Count) - 1)) / 72, 0, 0.25);
            }

            List<(int First, int Last)> ranges = PageRows();
            if (ranges[0] is (int top, int bottom) && bottom >= top)
            {
                setup.TopMargin = Math.Max(0, rows[top].Top) / 72;
                setup.BottomMargin = Math.Clamp((height - Bottom(bottom)) / 72, 0, 0.25);
            }

            List<BlockDraft> furniture = [.. first.Blocks.Where(Furniture)];
            if (furniture.Where(b => b.Box.CenterY < height / 2).Select(b => b.Box.Top).DefaultIfEmpty(-1).Min() is >= 0 and double head)
            {
                setup.HeaderMargin = head / 72;
            }

            if (furniture.Where(b => b.Box.CenterY >= height / 2).Select(b => b.Box.Bottom).DefaultIfEmpty(-1).Max() is >= 0 and double foot)
            {
                setup.FooterMargin = Math.Max(0, height - foot) / 72;
            }

            if (scenes.Count == 1)
            {
                setup.FitToPage = true;
                (setup.FitToWidth, setup.FitToHeight) = (1, 1);
            }
        }

        /// <summary>SpreadsheetML's number for the paper of a page so wide and high (points, the short side first), or null for another size.</summary>
        private static int? PaperOf(double narrow, double wide)
        {
            (double Narrow, double Wide, int Code)[] papers =
            [
                (612, 792, 1), (612, 1008, 5), (595.3, 841.9, 9), (841.9, 1190.6, 8), (419.5, 595.3, 11), (792, 1224, 3),
                (522, 756, 7), (515.9, 728.5, 13),
            ];
            foreach ((double n, double w, int code) in papers)
            {
                if (Math.Abs(narrow - n) < 3 && Math.Abs(wide - w) < 3)
                {
                    return code;
                }
            }

            return null;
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
                foreach (TableDraft table in Grids(scene))
                {
                    (List<double> lefts, double right) = Columns(table);
                    columnsOf[table] = (lefts, right);
                    candidates.AddRange(lefts.Select(x => (x, true)));
                    foreach (CellDraft cell in table.Cells)
                    {
                        // A ruled cell that starts away from its column's left: the grid has more columns than the table.
                        if (RuledLeft(cell, scene) && Math.Abs(cell.Box.Left - lefts[Math.Min(cell.Column, lefts.Count - 1)]) > 1)
                        {
                            candidates.Add((cell.Box.Left, true));
                        }

                        if (Split(cell, scene) is { } parts)
                        {
                            candidates.AddRange(parts.Skip(1).Select(part => (Box([.. part.SelectMany(w => w)]).Left, false)));
                        }
                    }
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
                // A grid's column lefts stay apart however narrow its columns: a printed sheet shrunk to its page.
                while (end < candidates.Count && candidates[end].X - candidates[i].X <= EdgeTolerance
                    && !(candidates[end].Keep && candidates[end].X - candidates[i].X > 1 && candidates.Skip(i).Take(end - i).Any(c => c.Keep)))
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
        private IEnumerable<List<PageWord>> Loose(PageScene scene)
        {
            return LoosePieces(scene).SelectMany(l => l.Pieces);
        }

        /// <summary>The lines outside tables with their pieces, worked out once a page: column edges and rows both read them.</summary>
        private List<(PageLine Line, List<List<PageWord>> Pieces)> LoosePieces(PageScene scene)
        {
            if (!loosePieces.TryGetValue(scene, out List<(PageLine, List<List<PageWord>>)>? found))
            {
                List<SceneRule> ruled = Uprights(scene);
                loosePieces[scene] = found = [.. LooseLines(scene).Select(line => (line, Pieces(line, ruled)))];
            }

            return found;
        }

        /// <summary>A cell's lines grouped by level: lines side by side (the analysis may part a line at a wide gap) as one, left to right.</summary>
        private static List<List<PageWord>> Levels(List<PageLine> lines)
        {
            List<(PageBox Box, List<PageWord> Words)> levels = [];
            foreach (PageLine line in lines.OrderBy(l => l.Box.Top))
            {
                int at = levels.FindIndex(l => line.IsHorizontal && line.Box.CenterY >= l.Box.Top && line.Box.CenterY <= l.Box.Bottom);
                if (at < 0)
                {
                    levels.Add((line.Box, [.. line.Words]));
                }
                else
                {
                    levels[at] = (levels[at].Box.Union(line.Box), [.. levels[at].Words, .. line.Words]);
                }
            }

            return [.. levels.Select(l => l.Words.OrderBy(w => w.Box.Left).ToList())];
        }

        /// <summary>A level's words parted where an upright rule stands between two of them.</summary>
        private static List<List<PageWord>> Parted(List<PageWord> words, List<SceneRule> uprights)
        {
            List<List<PageWord>> pieces = [[]];
            for (int i = 0; i < words.Count; i++)
            {
                if (i > 0 && Ruled(words[i - 1].Box, words[i].Box, uprights))
                {
                    pieces.Add([]);
                }

                pieces[^1].Add(words[i]);
            }

            return pieces;
        }

        /// <summary>Whether an upright rule stands on a cell's left side, through its middle: the cell starts where a grid's column does.</summary>
        private bool RuledLeft(CellDraft cell, PageScene scene)
        {
            if (cell.Box.IsEmpty)
            {
                return false;
            }

            double middle = cell.Box.CenterY;
            List<SceneRule> ruled = Uprights(scene);
            for (int i = FirstAt(ruled, cell.Box.Left - 1.5); i < ruled.Count && ruled[i].At <= cell.Box.Left + 1.5; i++)
            {
                if (ruled[i].From <= middle && ruled[i].To >= middle)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>The index of the first of <paramref name="rules"/> (sorted by where they stand) that stands at or after <paramref name="at"/>.</summary>
        private static int FirstAt(List<SceneRule> rules, double at)
        {
            int lo = 0, hi = rules.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (rules[mid].At < at)
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid;
                }
            }

            return lo;
        }

        /// <summary>
        /// Whether any upright rule of <paramref name="ruled"/> stands where it could part the lines' words (<see cref="Ruled"/>):
        /// past the left end of their first word and before the right end of their last.
        /// </summary>
        private static bool RuleWithin(List<PageLine> lines, List<SceneRule> ruled)
        {
            double left = double.PositiveInfinity, right = double.NegativeInfinity;
            foreach (PageLine line in lines)
            {
                foreach (PageWord word in line.Words)
                {
                    left = Math.Min(left, word.Box.Right);
                    right = Math.Max(right, word.Box.Left);
                }
            }

            int first = FirstAt(ruled, left - 0.3);
            return first < ruled.Count && ruled[first].At <= right + 0.3;
        }

        /// <summary>The page's upright rules, sorted by where they stand.</summary>
        private List<SceneRule> Uprights(PageScene scene)
        {
            if (!uprights.TryGetValue(scene, out List<SceneRule>? found))
            {
                uprights[scene] = found = [.. scene.Rules.Where(r => !r.Horizontal).OrderBy(r => r.At)];
            }

            return found;
        }

        /// <summary>
        /// A table cell whose lines rules split into pieces (a grid's cells the table took for one): its parts, each the
        /// pieces of its lines that start between the same two splits, line by line.
        /// </summary>
        private List<List<List<PageWord>>>? Split(CellDraft cell, PageScene scene)
        {
            if (!splits.TryGetValue(cell, out List<List<List<PageWord>>>? parts))
            {
                splits[cell] = parts = SplitOf(cell, scene);
            }

            return parts;
        }

        private List<List<List<PageWord>>>? SplitOf(CellDraft cell, PageScene scene)
        {
            List<SceneRule> ruled = Uprights(scene);
            if (ruled.Count > 0 && cell.Lines.Count > 0 && !RuleWithin(cell.Lines, ruled))
            {
                // No upright rule stands between the text's left and right ends: nothing parts it.
                return null;
            }

            if (ruled.Count == 0 || cell.Lines.Count == 0)
            {
                return null;
            }

            List<List<List<PageWord>>> lines = [.. Levels(cell.Lines).Select(level => Parted(level, ruled))];

            List<double> splits = [.. lines.SelectMany(l => l.Skip(1)).Select(piece => piece[0].Box.Left).Order()];
            if (splits.Count == 0)
            {
                return null;
            }

            List<double> starts = [splits[0]];
            foreach (double x in splits)
            {
                if (x - starts[^1] > 3)
                {
                    starts.Add(x);
                }
            }

            List<List<List<PageWord>>> parts = [.. Enumerable.Range(0, starts.Count + 1).Select(_ => new List<List<PageWord>>())];
            foreach (List<PageWord> piece in lines.SelectMany(l => l))
            {
                double left = piece[0].Box.Left;
                parts[starts.Count(x => x <= left + 1.5)].Add(piece);
            }

            parts.RemoveAll(part => part.Count == 0);
            return parts.Count > 1 ? parts : null;
        }

        private static IEnumerable<PageLine> LooseLines(PageScene scene)
        {
            return scene.Blocks.Where(b => !Furniture(b)).SelectMany(b => b.Lines).Concat(scene.Figures.SelectMany(f => f.Lines))
                .Concat(scene.Tables.Where(Box).SelectMany(t => t.Cells).SelectMany(c => c.Lines)).Concat(Unplaced(scene));
        }

        /// <summary>
        /// The words the layout placed in no block, table or figure, as lines: the invisible text OCR laid over a scan cut into
        /// strips, text over a picture behind the whole page, or a note printed beside a table's rows.
        /// </summary>
        /// <summary>Whether a word stands on the page, not past its left or right edge where the page clips it off.</summary>
        private static bool OnPage(PageWord word, PageScene scene) => word.Box.CenterX >= scene.Bounds.Left && word.Box.CenterX <= scene.Bounds.Right;

        private static IEnumerable<PageLine> Unplaced(PageScene scene)
        {
            HashSet<PageGlyph> placed = new(ReferenceEqualityComparer.Instance);
            IEnumerable<PageLine> placedLines = scene.Blocks.SelectMany(b => b.Lines).Concat(scene.Figures.SelectMany(f => f.Lines))
                .Concat(scene.Tables.SelectMany(t => t.Cells).SelectMany(c => c.Lines));
            foreach (PageLine line in placedLines)
            {
                placed.UnionWith(line.Words.SelectMany(w => w.Glyphs));
            }

            foreach (PageLine line in scene.Content.Lines)
            {
                // Runs of the line's words none of whose glyphs went anywhere, such as a note printed beside a table's rows.
                List<PageWord> run = [];
                foreach (PageWord word in line.Words)
                {
                    if (word.Glyphs.All(g => !placed.Contains(g)))
                    {
                        run.Add(word);
                        continue;
                    }

                    if (run.Count > 0)
                    {
                        yield return new PageLine(run);
                        run = [];
                    }
                }

                if (run.Count > 0)
                {
                    yield return run.Count == line.Words.Count ? line : new PageLine(run);
                }
            }
        }

        /// <summary>The page's tables of more than one cell; a box around text is no table on a sheet, its lines are text.</summary>
        private static IEnumerable<TableDraft> Grids(PageScene scene)
        {
            return scene.Tables.Where(t => !Box(t));
        }

        /// <summary>
        /// Whether a table is one cell: a box drawn around text, such as a spreadsheet printed with an outline around a column
        /// of labels, whose lines belong in the rows level with them.
        /// </summary>
        private static bool Box(TableDraft table)
        {
            return table.Rows == 1 && table.Columns == 1;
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

        /// <summary>
        /// The sheet column a left edge falls in: the last column starting at or before it, or a little after it (less than
        /// halfway to the column before).
        /// </summary>
        private int ColumnAt(double x)
        {
            int found = 0;
            for (int i = 0; i < edges.Count && edges[i] <= x + (i == 0 ? EdgeTolerance : Math.Min(EdgeTolerance, Math.Max(0.5, (edges[i] - edges[i - 1]) / 2))); i++)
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
            foreach (TableDraft table in Grids(scene))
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

            // Figures and a scanned page go over the cells as pictures, from a row at their top.
            foreach (FigureDraft figure in scene.Figures)
            {
                PageBox box = figure.Box.Intersect(scene.Bounds);
                if (box.Width >= 1 && box.Height >= 1)
                {
                    pictures.Add(new Picture(page, scene, box, figure));
                    bands.Add((box.Top, box.Bottom, null, -1, []));
                }
            }

            if (scene.Scan is PageImage scan && scan.Shown.Intersect(scene.Bounds) is { Width: >= 1, Height: >= 1 } scanned)
            {
                pictures.Add(new Picture(page, scene, scanned, null));
                bands.Add((scanned.Top, scanned.Bottom, null, -1, []));
            }

            List<Piece> loose = [];
            foreach ((PageLine line, List<List<PageWord>> linePieces) in LoosePieces(scene))
            {
                foreach (List<PageWord> piece in linePieces)
                {
                    // Words set past the page's edge are clipped off it: a title centred across two printed pages.
                    List<PageWord> words = [.. piece.Where(w => OnPage(w, scene))];
                    if (words.Count == 0)
                    {
                        continue;
                    }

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

            // Empty rows of a ruled grid: two level rules, one above the other, with nothing between them.
            List<SceneRule> levelRules = [.. scene.Rules.Where(r => r.Horizontal && r.To - r.From >= 24).OrderBy(r => r.At)];
            for (int i = 0; i + 1 < levelRules.Count; i++)
            {
                // The next rule below over most of the same width; one more than 36 points down leaves no empty row, so the
                // search stops there (the rules are sorted by where they stand).
                SceneRule upper = levelRules[i];
                int next = -1;
                for (int j = i + 1; j < levelRules.Count && levelRules[j].At - upper.At <= 36; j++)
                {
                    SceneRule r = levelRules[j];
                    if (r.At - upper.At > RuleTolerance * 2
                        && Math.Min(r.To, upper.To) - Math.Max(r.From, upper.From) >= Math.Min(r.To - r.From, upper.To - upper.From) * 0.8)
                    {
                        next = j;
                        break;
                    }
                }

                if (next < 0)
                {
                    continue;
                }

                // Rules between the two stand at sorted places between theirs.
                SceneRule lower = levelRules[next];
                if (bands.Any(b => b.Top < lower.At - 1 && b.Bottom > upper.At + 1)
                    || levelRules.Skip(i + 1).Take(next - i - 1).Any(r => r.At > upper.At + RuleTolerance && r.At < lower.At - RuleTolerance && r.From < lower.To && r.To > lower.From))
                {
                    continue;
                }

                bands.Add((upper.At, lower.At, null, -1, []));
            }

            bands.Sort((a, b) => a.Top != b.Top ? a.Top.CompareTo(b.Top) : a.TableRow.CompareTo(b.TableRow));
            Dictionary<(TableDraft, int), int> rowOf = [];
            (double Top, double Bottom) level = (double.NaN, double.NaN);
            HashSet<TableDraft> levelTables = new(ReferenceEqualityComparer.Instance);
            foreach ((double top, double bottom, TableDraft? table, int tableRow, List<Piece> bandPieces) in bands)
            {
                // Bands level with each other, each one's middle inside the other or both starting together, are one row:
                // the rows of tables side by side, as a spreadsheet printed with a box around each block of cells comes out,
                // where one table's row may stand beside two of the other's.
                double middle = (top + bottom) / 2, levelMiddle = (level.Top + level.Bottom) / 2;
                bool joins = rows.Count > 0 && rows[^1].Page == page && ((middle >= level.Top && middle < level.Bottom
                    && levelMiddle >= top && levelMiddle < bottom) || (table is not null && Math.Abs(top - level.Top) <= 1.5 && !levelTables.Contains(table)));
                if (!joins)
                {
                    level = (top, bottom);
                    levelTables.Clear();
                    rows.Add(new RowBand(page, top, bottom));
                }

                if (table is not null)
                {
                    levelTables.Add(table);
                }

                int row = rows.Count - 1;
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

            foreach (TableDraft table in Grids(scene))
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
                    double start = lefts[Math.Min(cell.Column, lefts.Count - 1)];
                    if (!RuledLeft(cell, scene) && cell.Lines.Count > 0 && PageBox.Around(cell.Lines.Select(l => l.Box)).Left is double written
                        && written < start - CellPadding * 2
                        && table.Cells.Count(c => c.Row == cell.Row && c.Lines.Count > 0) == 1)
                    {
                        // Text alone in its row starting well left of its column, as a title over an unruled table: where it starts.
                        start = written;
                    }

                    int column = ColumnAt(RuledLeft(cell, scene) ? cell.Box.Left : start);
                    int after = cell.Column + Math.Max(cell.ColumnSpan, 1);
                    int lastColumn = after < lefts.Count ? ColumnAt(lefts[after]) - 1 : LastColumnBefore(right);
                    PageBox box = cell.Box.IsEmpty ? PageBox.Around(cell.Lines.Select(l => l.Box)) : cell.Box;
                    if (cell.Lines.Any(l => l.Words.Any(w => !OnPage(w, scene))))
                    {
                        // Words set past the page's edge are clipped off it, such as a title centred across two printed
                        // pages: the cell keeps the words it shows, from where they start.
                        List<PageLine> shown = [.. cell.Lines.Select(l => l.Words.Where(w => OnPage(w, scene)).ToList()).Where(w => w.Count > 0).Select(w => new PageLine(w))];
                        if (shown.Count > 0)
                        {
                            PageBox around = PageBox.Around(shown.Select(l => l.Box));
                            int at = ColumnAt(around.Left);
                            pieces.Add(new Piece
                            {
                                Scene = scene,
                                Lines = shown,
                                Box = around,
                                Text = Paragraphs.Text(shown),
                                Glyphs = [.. shown.SelectMany(l => l.Words).SelectMany(w => w.Glyphs)],
                                Alignment = SceneAlignment.Left,
                                Row = first,
                                LastRow = Math.Max(first, last),
                                Column = at,
                                LastColumn = at,
                            });
                        }

                        continue;
                    }

                    PageBox frame = Frame(cell, scene);
                    if (!RuledLeft(cell, scene) && frame.Left < box.Left - 1 && frame.Right > box.Right + 1)
                    {
                        // A cell found from its text that stands outside the rules round it, as a heading over several
                        // columns: the columns between its rules.
                        int from = edges.FindIndex(x => x >= frame.Left - 1), to = edges.FindLastIndex(x => x < frame.Right - 1);
                        if (from >= 0 && to > from && (column < from || column > to))
                        {
                            (column, lastColumn) = (from, to);
                        }
                    }

                    if (Split(cell, scene) is { } parts)
                    {
                        // Rules part the cell's line: each part a cell of its own, where it starts.
                        foreach (List<List<PageWord>> part in parts)
                        {
                            List<PageWord> words = [.. part.SelectMany(w => w)];
                            PageBox around = Box(words);
                            int at = ColumnAt(around.Left);
                            pieces.Add(new Piece
                            {
                                Scene = scene,
                                Lines = cell.Lines,
                                Box = around,
                                Text = string.Join("\n", part.Select(Join)),
                                Glyphs = [.. words.SelectMany(w => w.Glyphs)],
                                Alignment = SceneAlignment.Left,
                                Row = first,
                                LastRow = first,
                                Column = at,
                                LastColumn = at,
                            });
                        }

                        continue;
                    }

                    pieces.Add(new Piece
                    {
                        Scene = scene,
                        Lines = cell.Lines,
                        Box = box,
                        Text = Paragraphs.Text(cell.Lines),
                        Glyphs = [.. cell.Lines.SelectMany(l => l.Words).SelectMany(w => w.Glyphs)],
                        Cell = cell,
                        Frame = frame,
                        Alignment = cell.Lines.Count == 0 || frame.IsEmpty ? SceneAlignment.Left : PageScene.AlignmentIn(cell.Lines, frame),
                        Row = first,
                        LastRow = Math.Max(first, last),
                        Column = column,
                        LastColumn = Math.Max(column, lastColumn),
                    });
                }
            }
        }

        /// <summary>
        /// Leaves out the columns no cell starts in, such as an edge a line of text shared only with a piece that went into
        /// a table row: their width goes to the column on their left.
        /// </summary>
        private void DropEmptyColumns()
        {
            bool[] used = new bool[edges.Count];
            used[0] = true;
            foreach (Piece piece in pieces)
            {
                used[piece.Column] = true;
            }

            if (Array.TrueForAll(used, u => u))
            {
                return;
            }

            int[] map = new int[edges.Count];
            List<double> kept = [];
            for (int i = 0; i < edges.Count; i++)
            {
                if (used[i])
                {
                    kept.Add(edges[i]);
                }

                map[i] = kept.Count - 1;
            }

            foreach (Piece piece in pieces)
            {
                piece.Column = map[piece.Column];
                piece.LastColumn = Math.Max(piece.Column, map[Math.Clamp(piece.LastColumn, 0, map.Length - 1)]);
            }

            edges = kept;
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

        /// <summary>
        /// The top of each row of a table: just above the highest line of text in the cells of one row starting in it, else the
        /// highest top of its cells, else between its neighbours. Text goes first: the boxes of a grid read from its rules can
        /// stand a row off where the rules are drawn as boxes around blocks of cells.
        /// </summary>
        private static List<double> RowTops(TableDraft table)
        {
            // The cells of each row, in the table's order.
            ILookup<int, CellDraft> byRow = table.Cells.ToLookup(c => c.Row);
            List<double?> tops = [.. Enumerable.Range(0, table.Rows).Select(r =>
            {
                List<CellDraft> cells = [.. byRow[r].Where(c => !c.Box.IsEmpty)];
                List<double> text = [.. byRow[r].Where(c => c.RowSpan <= 1).SelectMany(c => c.Lines).Select(l => l.Box.Top)];
                if (text.Count == 0)
                {
                    return cells.Count == 0 ? (double?)null : cells.Min(c => c.Box.Top);
                }

                // A cell's box from its rules starting above the text and below the row before's text, as in a row whose
                // text sits at its bottom, is where the row starts.
                double first = text.Min();
                double before = byRow[r - 1].SelectMany(c => c.Lines).Select(l => l.Box.Bottom).DefaultIfEmpty(double.NegativeInfinity).Max();
                List<double> ruled = [.. cells.Where(c => c.RowSpan <= 1 && c.Box.Top < first - 2 && c.Box.Top >= before - 0.5 && first - c.Box.Top <= 72).Select(c => c.Box.Top)];
                return ruled.Count > 0 ? ruled.Max() : first - 2;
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
                Cell(piece, placed);
                Links(piece, linked);
            }

            Dashes();

            Heights();
            Widths(placed.Values);
            Fills();
            Borders();
            Pictures();
        }

        private void Cell(Piece piece, Dictionary<(int Row, int Column), Piece> placed)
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
            if (number)
            {
                numberColumns.Add(piece.Column);
            }
            else if (values is not null && text is "-" or "\u2013" or "\u2014")
            {
                dashes.Add(piece);
            }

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
                    Vertical = piece.Cell is CellDraft cell ? Vertical(cell, piece.Frame) : CellAlignment.Default.Vertical,
                    WrapText = text.Contains('\n', StringComparison.Ordinal) || piece.Lines.Count > 1,
                    TextRotation = Rotation(piece.Lines),
                },
            };

            if (style != CellStyle.Default)
            {
                sheet[piece.Row, piece.Column].Style = style;
            }

            int lastRow = Math.Min(piece.LastRow, CellAddress.MaxRows - 1), lastColumn = Math.Min(piece.LastColumn, CellAddress.MaxColumns - 1);
            RangeAddress range = Clear(new RangeAddress(piece.Row, piece.Column, lastRow, lastColumn), placed);
            sheet.MergedCells.AddRead(range);
        }

        /// <summary>
        /// A merge's range cut back to stop before any other text in it, as that of an L-shaped cell round a box: a sheet
        /// shows only the first cell of a merge.
        /// </summary>
        private static RangeAddress Clear(RangeAddress range, Dictionary<(int Row, int Column), Piece> placed)
        {
            if (range.First == range.Last)
            {
                return range;
            }

            (int top, int left) = (range.First.Row, range.First.Column);
            int lastRow = range.Last.Row, lastColumn = range.Last.Column;

            // By the range's cells or by the pieces, whichever are fewer.
            if (range.CellCount <= placed.Count)
            {
                for (int row = top; row <= range.Last.Row; row++)
                {
                    for (int column = left; column <= range.Last.Column; column++)
                    {
                        if (placed.TryGetValue((row, column), out Piece? other))
                        {
                            Keep(row, column, other);
                        }
                    }
                }
            }
            else
            {
                foreach (((int row, int column), Piece other) in placed)
                {
                    if (row >= top && row <= range.Last.Row && column >= left && column <= range.Last.Column)
                    {
                        Keep(row, column, other);
                    }
                }
            }

            return new RangeAddress(top, left, lastRow, lastColumn);

            void Keep(int row, int column, Piece other)
            {
                if ((row, column) == (top, left) || other.Text.AsSpan().Trim("\u200B \t\n").IsEmpty)
                {
                    return;
                }

                if (row > top)
                {
                    lastRow = Math.Min(lastRow, row - 1);
                }
                else
                {
                    lastColumn = Math.Min(lastColumn, column - 1);
                }
            }
        }

        /// <summary>
        /// A lone dash among numbers is a zero, as an accounting format prints one: in a column that holds numbers, the cell
        /// becomes 0 with a format that shows it as the dash it was.
        /// </summary>
        private void Dashes()
        {
            foreach (Piece piece in dashes.Where(p => numberColumns.Contains(p.Column)))
            {
                Cell cell = sheet[piece.Row, piece.Column];
                string dash = cell.Value.Text;
                cell.Value = CellValue.FromNumber(0);
                cell.Style = cell.Style with { NumberFormat = $"#,##0;-#,##0;\"{dash}\"" };
            }
        }

        /// <summary>
        /// The box a table cell's text sits in. A table found from its text alone gives each cell only its text's box; where
        /// rules are drawn round that text, as a grid printed with its rules, the nearest rule on each side bounds it instead.
        /// </summary>
        private static PageBox Frame(CellDraft cell, PageScene scene)
        {
            if (cell.Box.IsEmpty || cell.Lines.Count == 0)
            {
                return cell.Box;
            }

            PageBox text = PageBox.Around(cell.Lines.Select(l => l.Box));
            if (Math.Abs(cell.Box.Left - text.Left) > 1 || Math.Abs(cell.Box.Top - text.Top) > 1
                || Math.Abs(cell.Box.Right - text.Right) > 1 || Math.Abs(cell.Box.Bottom - text.Bottom) > 1)
            {
                return cell.Box;
            }

            double top = text.Top, bottom = text.Bottom, left = text.Left, right = text.Right;
            foreach (SceneRule rule in scene.Rules)
            {
                if (rule.Horizontal && rule.From <= text.CenterX && rule.To >= text.CenterX)
                {
                    if (rule.At <= text.Top + 1 && text.Top - rule.At <= 60 && (top == text.Top || rule.At > top))
                    {
                        top = rule.At;
                    }
                    else if (rule.At >= text.Bottom - 1 && rule.At - text.Bottom <= 60 && (bottom == text.Bottom || rule.At < bottom))
                    {
                        bottom = rule.At;
                    }
                }
                else if (!rule.Horizontal && rule.From <= text.CenterY && rule.To >= text.CenterY)
                {
                    if (rule.At <= text.Left + 1 && text.Left - rule.At <= 120 && (left == text.Left || rule.At > left))
                    {
                        left = rule.At;
                    }
                    else if (rule.At >= text.Right - 1 && rule.At - text.Right <= 120 && (right == text.Right || rule.At < right))
                    {
                        right = rule.At;
                    }
                }
            }

            return new PageBox(left, top, right, bottom);
        }

        /// <summary>
        /// Where a table cell's text sits in its box: in the middle when the space above and below it is about the same, at the
        /// bottom when there is clearly less below, otherwise at the top.
        /// </summary>
        private static CellVerticalAlignment Vertical(CellDraft cell, PageBox frame)
        {
            if (frame.IsEmpty || cell.Lines.Count == 0)
            {
                return CellVerticalAlignment.Top;
            }

            PageBox text = PageBox.Around(cell.Lines.Select(l => l.Box));
            double above = text.Top - frame.Top, below = frame.Bottom - text.Bottom;
            if (above < 3 && below < 3)
            {
                return CellVerticalAlignment.Top;
            }

            if (Math.Abs(above - below) <= Math.Max(2, (above + below) * 0.2))
            {
                return CellVerticalAlignment.Center;
            }

            return below < above ? CellVerticalAlignment.Bottom : CellVerticalAlignment.Top;
        }

        /// <summary>The style most of the glyphs are set in, by characters, as a cell font.</summary>
        private static CellFont Font(IReadOnlyList<PageGlyph> glyphs)
        {
            if (glyphs.Count == 0)
            {
                return CellFont.Default;
            }

            // Glyphs with one font, render mode, size and colour object have one style: counted by those first, the style
            // worked out once each, in the order the glyphs first show them.
            Dictionary<GlyphKey, (PageGlyph First, int Count)> byKey = new(GlyphKey.Comparer);
            foreach (PageGlyph glyph in glyphs)
            {
                GlyphKey key = new(glyph.Font, glyph.RenderMode, Math.Round(glyph.Size * 2) / 2, glyph.Color);
                (PageGlyph first, int count) = byKey.TryGetValue(key, out var seen) ? seen : (glyph, 0);
                byKey[key] = (first, count + glyph.Text.Length);
            }

            Dictionary<SceneTextStyle, int> counts = [];
            foreach ((GlyphKey key, (PageGlyph first, int count)) in byKey)
            {
                SceneTextStyle style = SceneTextStyle.Of(first) with { Size = key.Size };
                counts[style] = counts.GetValueOrDefault(style) + count;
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
                        sheet.Hyperlinks.Add(new RangeAddress(piece.Row, piece.Column, piece.Row, piece.Column), XmlChars.Clean(uri));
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
                double set = Math.Round(Math.Clamp(height * RowScale, 1, 409) * 4) / 4;
                heights.Add(set / RowScale);
                sheet.Rows[i].Height = set;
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
                double width = Math.Round(Math.Clamp(points / PointsPerCharacter, 0.5, MaxWidth) * 100) / 100;
                widths.Add(width * PointsPerCharacter);
                sheet.Columns[i].Width = width;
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
                string text = XmlChars.Clean(block.Text).Replace("&", "&&", StringComparison.Ordinal);
                if (block.Role == LayoutRole.PageNumber || PageNumber().IsMatch(text))
                {
                    string number = (scene.Index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    text = Regex.Replace(text, $@"(?<!\d){number}(?!\d)", "&P", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                }

                StringBuilder part = block.Box.CenterX < scene.Width / 3 ? left : block.Box.CenterX > scene.Width * 2 / 3 ? right : center;
                if (part.Length == 0)
                {
                    // Set in the font it was printed in, so a small running header does not print at Excel's 11 points.
                    CellFont font = Font([.. block.Lines.SelectMany(l => l.Words).SelectMany(w => w.Glyphs)]);
                    string style = font.Bold ? (font.Italic ? "Bold Italic" : "Bold") : font.Italic ? "Italic" : "Regular";
                    part.Append("&\"").Append(font.Name.Replace("\"", "", StringComparison.Ordinal)).Append(',').Append(style).Append('"')
                        .Append('&').Append(Math.Clamp((int)Math.Round(font.Size), 1, 409).ToString(System.Globalization.CultureInfo.InvariantCulture))
                        .Append(text.Length > 0 && char.IsAsciiDigit(text[0]) ? " " : "").Append(text);
                }
                else
                {
                    part.Append(' ').Append(text);
                }
            }

            string code = (left.Length > 0 ? "&L" + left : "") + (center.Length > 0 ? "&C" + center : "") + (right.Length > 0 ? "&R" + right : "");
            int end = code.Length <= 255 ? code.Length : char.IsHighSurrogate(code[254]) ? 254 : 255;
            return code.Length == 0 ? null : code[..end];
        }

        /// <summary>What the sheet cannot hold of a page: a scan's text, and shapes drawn outside figures that are no rule or fill.</summary>
        private void Warn(PageScene scene)
        {
            int page = scene.Index + 1;
            if (scene.Scan is not null)
            {
                warnings.Add(ConversionWarningKind.LayoutApproximated, $"Page {page} is a scanned picture with no text; its sheet shows it as a picture, without its text in cells.");
                return;
            }

            if (scene.Shapes.Any(s => s.Role == SceneShapeRole.None && !s.IsArtifact && s.Kind is not (SceneShapeKind.Line or SceneShapeKind.Rectangle)
                && !scene.Figures.Any(f => f.Box.Contains(s.Bounds.CenterX, s.Bounds.CenterY))))
            {
                warnings.Add(ConversionWarningKind.DrawingDropped, "Shapes drawn on the pages outside figures, other than lines and boxes, are left out.");
            }
        }

        /// <summary>The rows of each page: the first and last, or an empty range for a page with none.</summary>
        private List<(int First, int Last)> PageRows()
        {
            List<(int First, int Last)> ranges = [.. Enumerable.Repeat((0, -1), scenes.Count)];
            for (int i = 0; i < rows.Count && i < heights.Count; i++)
            {
                (int first, int last) = ranges[rows[i].Page];
                ranges[rows[i].Page] = (last < first ? i : first, i);
            }

            return ranges;
        }

        private double Bottom(int row) => rows[row].Top + heights[row];

        private double Right(int column) => edges[column] + widths[column];

        /// <summary>
        /// Filled boxes on the page (cell shading in tables, and boxes outside them that are not part of a figure) fill the
        /// cells whose middles they cover, the last painted on top, artifacts too (Excel marks its cell shading so); white
        /// leaves a cell unfilled.
        /// </summary>
        private void Fills()
        {
            List<(int First, int Last)> ranges = PageRows();
            Dictionary<(int Row, int Column), Rgba8> fills = [];
            for (int page = 0; page < scenes.Count; page++)
            {
                (int first, int last) = ranges[page];
                PageScene scene = scenes[page];
                foreach (SceneShape shape in scene.Shapes)
                {

                    if (!Filling(shape, scene))
                    {
                        continue;
                    }

                    PageBox box = shape.Bounds;
                    (int from, int to) = (FirstMiddle(box.Left, inclusive: true), FirstMiddle(box.Right, inclusive: false));
                    for (int row = first; row <= last && from < to; row++)
                    {
                        double y = (rows[row].Top + Bottom(row)) / 2;
                        if (y < box.Top || y > box.Bottom)
                        {
                            continue;
                        }

                        for (int column = from; column < to && Visit(); column++)
                        {
                            if (fills.ContainsKey((row, column)) || Take())
                            {
                                fills[(row, column)] = shape.Fill!.Value;
                            }
                        }
                    }
                }
            }

            foreach (((int row, int column), Rgba8 fill) in fills)
            {
                if (row < CellAddress.MaxRows && column < CellAddress.MaxColumns && !(fill.R == 255 && fill.G == 255 && fill.B == 255))
                {
                    Cell cell = sheet[row, column];
                    cell.Style = cell.Style with { Fill = CellFill.Solid(CellColor.FromRgb(fill.R, fill.G, fill.B)) };
                }
            }
        }

        /// <summary>The first column whose middle is past <paramref name="x"/>, or at it when <paramref name="inclusive"/>.</summary>
        private int FirstMiddle(double x, bool inclusive)
        {
            int lo = 0, hi = edges.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                double middle = (edges[mid] + Right(mid)) / 2;
                if (middle < x || (!inclusive && middle == x))
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid;
                }
            }

            return lo;
        }

        /// <summary>Counts a cell looked at; false when the workbook's budget for that is spent.</summary>
        private bool Visit() => budget.Visits-- > 0 || Spent();

        /// <summary>Counts a cell to be styled; false when the workbook's budget for that is spent.</summary>
        private bool Take() => budget.Cells-- > 0 || Spent();

        private bool Spent()
        {
            if (!budget.Warned)
            {
                budget.Warned = true;
                warnings.Add(ConversionWarningKind.FormattingDropped, "The pages' fills and rules cover too many cells; some cells are left without their shading or borders.");
            }

            return false;
        }

        private static bool Filling(SceneShape shape, PageScene scene)
        {
            return shape is { Filled: true, Fill: not null, Kind: SceneShapeKind.Rectangle, Role: SceneShapeRole.CellFill or SceneShapeRole.None }
                && shape.Bounds.Width > SceneRule.MaxBar && shape.Bounds.Height > SceneRule.MaxBar
                && !scene.Figures.Any(f => f.Box.Contains(shape.Bounds.CenterX, shape.Bounds.CenterY));
        }

        /// <summary>
        /// The page's rules as cell borders: a level rule on the top of the row starting at or below it (the bottom of the
        /// page's last row when none does) over the columns it covers half of, an upright one on the left of the column
        /// starting at or right of it over the rows it covers half of. Two thin rules close together are a double border.
        /// </summary>
        private void Borders()
        {
            List<(int First, int Last)> ranges = PageRows();
            Dictionary<(int Row, int Column), CellEdges> found = [];
            for (int page = 0; page < scenes.Count; page++)
            {
                (int first, int last) = ranges[page];
                if (last < first || edges.Count == 0)
                {
                    continue;
                }

                foreach (SceneRule rule in scenes[page].Rules)
                {
                    if (rule.Horizontal)
                    {
                        Level(rule, first, last, found);
                    }
                    else
                    {
                        Upright(rule, first, last, found);
                    }
                }
            }

            foreach (((int row, int column), CellEdges sides) in found)
            {
                if (row < CellAddress.MaxRows && column < CellAddress.MaxColumns)
                {
                    Cell cell = sheet[row, column];
                    cell.Style = cell.Style with
                    {
                        Borders = new CellBorders
                        {
                            Top = sides.Border(0),
                            Right = sides.Border(1),
                            Bottom = sides.Border(2),
                            Left = sides.Border(3),
                        },
                    };
                }
            }
        }

        private void Level(SceneRule rule, int first, int last, Dictionary<(int Row, int Column), CellEdges> found)
        {
            int row = -1, side = 0;
            for (int r = first; r <= last; r++)
            {
                if (rows[r].Top >= rule.At - RuleTolerance)
                {
                    row = r;
                    break;
                }
            }

            if (row < 0)
            {
                if (rule.At > Bottom(last) + 12)
                {
                    return;
                }

                (row, side) = (last, 2);
            }
            else if (row == first && rows[first].Top - rule.At > 24)
            {
                // Far above the page's first row: a rule of the page's header, not of a cell.
                return;
            }

            int from = edges.BinarySearch(rule.From);
            from = Math.Max((from < 0 ? ~from : from) - 2, 0);
            for (int column = from; column < edges.Count && edges[column] < rule.To && Visit(); column++)
            {
                double left = edges[column], right = Right(column);
                double overlap = Math.Min(rule.To, right) - Math.Max(rule.From, left);
                if (overlap > 0 && overlap >= ((right - left) / 2) - 0.5)
                {
                    Add(found, row, column, side, rule);
                }
            }
        }

        private void Upright(SceneRule rule, int first, int last, Dictionary<(int Row, int Column), CellEdges> found)
        {
            int column = edges.FindIndex(x => x >= rule.At - RuleTolerance), side = 3;
            if (column < 0)
            {
                if (rule.At > Right(edges.Count - 1) + 12)
                {
                    return;
                }

                (column, side) = (edges.Count - 1, 1);
            }

            // Only the rows the rule crosses are looked at, and counted.
            for (int row = FirstRowReaching(rule.From, first, last); row <= last && rows[row].Top < rule.To && Visit(); row++)
            {
                double top = rows[row].Top, bottom = Bottom(row);
                double overlap = Math.Min(rule.To, bottom) - Math.Max(rule.From, top);
                if (overlap > 0 && overlap >= ((bottom - top) / 2) - 0.5)
                {
                    Add(found, row, column, side, rule);
                }
            }
        }

        /// <summary>The first of a page's rows, in order of their tops, that reaches below a height on the page.</summary>
        private int FirstRowReaching(double at, int first, int last)
        {
            int low = first, high = last + 1;
            while (low < high)
            {
                int middle = (low + high) / 2;
                if (rows[middle].Top > at)
                {
                    high = middle;
                }
                else
                {
                    low = middle + 1;
                }
            }

            while (low > first && Bottom(low - 1) > at)
            {
                low--;
            }

            return low;
        }

        private void Add(Dictionary<(int Row, int Column), CellEdges> found, int row, int column, int side, SceneRule rule)
        {
            if (!found.TryGetValue((row, column), out CellEdges? cell))
            {
                if (!Take())
                {
                    return;
                }

                found[(row, column)] = cell = new CellEdges();
            }

            cell.Add(side, rule);
        }

        /// <summary>The figures and scans as pictures over the cells, each at its place and size on the page.</summary>
        private void Pictures()
        {
            List<(int First, int Last)> ranges = PageRows();
            int number = 0;
            foreach (Picture picture in pictures)
            {
                (int first, int last) = ranges[picture.Page];
                if (last < first || edges.Count == 0)
                {
                    continue;
                }

                ImageData image;
                try
                {
                    PageDraft draft = picture.Scene.Draft;
                    image = picture.Figure is FigureDraft figure ? ScenePictures.Of(pdf, figure, draft, dpi) : ScenePictures.Scan(pdf, draft, picture.Scene.Scan!, dpi);
                }
                catch (Exception e) when (e is PdfException or NotSupportedException or InvalidDataException or ArgumentException)
                {
                    warnings.Add(ConversionWarningKind.PictureDropped, "A picture that could not be drawn is left out.");
                    continue;
                }

                PageBox box = picture.Box;
                int row = first;
                for (int r = first; r <= last && rows[r].Top <= box.Top + 0.5; r++)
                {
                    row = r;
                }

                int column = 0;
                for (int c = 0; c < edges.Count && edges[c] <= box.Left + 0.5; c++)
                {
                    column = c;
                }

                if (row >= CellAddress.MaxRows || column >= CellAddress.MaxColumns)
                {
                    continue;
                }

                double dx = Math.Clamp(box.Left - edges[column], 0, widths[column]), dy = Math.Clamp(box.Top - rows[row].Top, 0, heights[row]);
                int width = Math.Max(1, (int)Math.Round(box.Width * 96 / 72)), height = Math.Max(1, (int)Math.Round(box.Height * 96 / 72));
                try
                {
                    SheetDrawing drawing = sheet.Drawings.AddPicture(new CellAddress(row, column), image.Bytes.ToArray(), width, height);
                    drawing.From = new DrawingPosition(new CellAddress(row, column), (long)Math.Round(dx * 12700), (long)Math.Round(dy * 12700));
                    drawing.Name = $"Picture {++number}";
                    if (picture.Figure?.AltText is { Length: > 0 } alt)
                    {
                        drawing.Description = XmlChars.Clean(alt);
                    }
                }
                catch (ArgumentException)
                {
                    warnings.Add(ConversionWarningKind.PictureDropped, "A picture in a format a workbook cannot hold is left out.");
                }
            }
        }
    }

    /// <summary>What a glyph's style is made from: its font, render mode, size to the half point and colour, objects by reference.</summary>
    private readonly record struct GlyphKey(PdfFont? Font, int Mode, double Size, PdfColor Color)
    {
        public static IEqualityComparer<GlyphKey> Comparer { get; } = new KeyComparer();

        private sealed class KeyComparer : IEqualityComparer<GlyphKey>
        {
            public bool Equals(GlyphKey x, GlyphKey y) => ReferenceEquals(x.Font, y.Font) && x.Mode == y.Mode && x.Size == y.Size && ReferenceEquals(x.Color, y.Color);

            public int GetHashCode(GlyphKey key) => HashCode.Combine(RuntimeHelpers.GetHashCode(key.Font), key.Mode, key.Size, RuntimeHelpers.GetHashCode(key.Color));
        }
    }

    /// <summary>The rules found on a cell's four sides, top, right, bottom and left, and whether each is doubled.</summary>
    private sealed class CellEdges
    {
        private readonly SceneRule?[] rules = new SceneRule?[4];
        private readonly bool[] doubled = new bool[4];

        public void Add(int side, SceneRule rule)
        {
            if (rules[side] is not SceneRule there)
            {
                rules[side] = rule;
                return;
            }

            double apart = Math.Abs(there.At - rule.At);
            if (apart is >= 0.8 and <= 4 && there.Width < 1.1 && rule.Width < 1.1)
            {
                doubled[side] = true;
            }
            else if (rule.Width > there.Width)
            {
                rules[side] = rule;
            }
        }

        /// <summary>Excel's border for a side: thin, medium or thick by the width, dashed or dotted as drawn, in its colour.</summary>
        public CellBorder Border(int side)
        {
            if (rules[side] is not SceneRule rule)
            {
                return CellBorder.None;
            }

            CellBorderStyle style = doubled[side] ? CellBorderStyle.Double : (rule.Width, rule.Dash) switch
            {
                ( < 1.1, SceneDash.Dashed) => CellBorderStyle.Dashed,
                (_, SceneDash.Dotted) => CellBorderStyle.Dotted,
                ( < 1.1, _) => CellBorderStyle.Thin,
                (_, SceneDash.Dashed) => CellBorderStyle.MediumDashed,
                ( < 2.1, _) => CellBorderStyle.Medium,
                _ => CellBorderStyle.Thick,
            };

            Rgba8 c = rule.Color;
            return new CellBorder(style, c.R == 0 && c.G == 0 && c.B == 0 ? default : CellColor.FromRgb(c.R, c.G, c.B));
        }
    }

    [GeneratedRegex(@"^\s*(page|side|seite|página|pagina|sida)?\s*\d+\s*((of|av|von|de|af)\s*\d+)?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PageNumber();
}
