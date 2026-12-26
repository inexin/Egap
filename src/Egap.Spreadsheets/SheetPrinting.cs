using Egami;
using Egami.Drawing;
using Egami.Pixels;

using Egap.Documents.Layout;
using Egap.Pdf;
using Egap.Spreadsheets.Printing;

namespace Egap.Spreadsheets;

/// <summary>How sheets lay out on pages to print, export to PDF or render as images.</summary>
public sealed record SheetPrintOptions
{
    /// <summary>The defaults: the print areas as set, the system's fonts and the standard substitutes.</summary>
    public static SheetPrintOptions Default { get; } = new();

    /// <summary>
    /// Where fonts come from and what stands in for the ones missing, as for documents; null for the system's fonts with the
    /// standard substitutes (Carlito for Calibri, Liberation Sans for Arial and so on).
    /// </summary>
    public FontSettings? Fonts { get; init; }

    /// <summary>Whether to print each sheet's used cells even where it has a print area, as Excel's Ignore print areas does.</summary>
    public bool IgnorePrintAreas { get; init; }

    /// <summary>The date and time headers and footers show for <c>&amp;D</c> and <c>&amp;T</c>; null for now.</summary>
    public DateTime? PrintTime { get; init; }

    /// <summary>
    /// The workbook's file path, for <c>&amp;F</c> (its name) and <c>&amp;Z</c> (its folder) in headers and footers; null
    /// leaves them empty, or uses the path a save to PDF writes beside it.
    /// </summary>
    public string? FilePath { get; init; }
}

/// <summary>How sheets export to PDF.</summary>
public sealed record SheetPdfOptions
{
    /// <summary>The defaults: an untagged PDF.</summary>
    public static SheetPdfOptions Default { get; } = new();

    /// <summary>How the sheets lay out on pages; null for <see cref="SheetPrintOptions.Default"/>.</summary>
    public SheetPrintOptions? Print { get; init; }

    /// <summary>
    /// Whether to write a tagged PDF: each print range a table of rows and cells, pictures as figures with their alternative
    /// text, and gridlines, fills, borders, headings, headers and footers marked as artifacts.
    /// </summary>
    public bool Tagged { get; init; }

    /// <summary>The PDF/A part and level to conform to, or none. The a levels are tagged.</summary>
    public PdfAConformance Conformance { get; init; }

    /// <summary>Whether to conform to PDF/UA-1, which is tagged and needs a language and a title.</summary>
    public bool UniversalAccessibility { get; init; }

    /// <summary>The document's language, such as <c>en-US</c>; null for the workbook culture's.</summary>
    public string? Language { get; init; }

    /// <summary>The document's title; null for the file name, or the first sheet's name.</summary>
    public string? Title { get; init; }

    /// <summary>
    /// The pages to write, such as <c>PdfPageRange.Parse("1-3,z")</c>; every page when <see langword="null"/> (the default).
    /// Pages are counted in print order, the chart sheets' pages after the others, and are written in the order chosen, each
    /// once. When pages are left out, the PDF gets page labels, so a viewer shows each page's place in the whole print.
    /// </summary>
    /// <remarks>
    /// The export throws an <see cref="ArgumentOutOfRangeException"/> when the range names a page the print does not have,
    /// and an <see cref="ArgumentException"/> when it chooses no page.
    /// </remarks>
    public PdfPageRange? Pages { get; init; }

    /// <summary>
    /// Stamps drawn on the new PDF after its pages (see <see cref="PdfStamp"/>): a watermark, page numbers, a Bates number,
    /// an image or another page, marked as page furniture, so tagged PDFs and PDF/UA stay valid. None by default.
    /// </summary>
    /// <remarks>
    /// Templates such as <c>{page}</c> and <c>{total-pages}</c> count the PDF's own pages, after <see cref="Pages"/>. Where the
    /// file must embed its fonts (PDF/A, PDF/UA), a text stamp without a <see cref="PdfStamp.Font"/> takes the workbook's
    /// normal font. PDF/A-1 has no transparency: a stamp with an <see cref="PdfStamp.Opacity"/> below 1 is drawn opaque, its
    /// colour blended toward white by the opacity, and <see cref="OnWarning"/> hears of it.
    /// </remarks>
    public IReadOnlyList<PdfStamp>? Stamps { get; init; }

    /// <summary>
    /// Called for each thing the export writes differently from what was asked, such as a see-through stamp drawn opaque in
    /// PDF/A-1 (<see cref="Egap.Documents.ConversionWarningKind.StampDrawnOpaque"/>), a shape printed as its text only or left out
    /// (<see cref="Egap.Documents.ConversionWarningKind.DrawingDropped"/>) and a picture that cannot be read
    /// (<see cref="Egap.Documents.ConversionWarningKind.PictureDropped"/>); null to hear of none.
    /// </summary>
    public Action<Egap.Documents.ConversionWarning>? OnWarning { get; init; }

    /// <summary>
    /// How the PDF is made smaller: a preset of <see cref="PdfOptimizeOptions"/> such as
    /// <see cref="PdfOptimizeOptions.Ebook"/>, changeable with <c>with</c>; null (the default) writes every picture as before.
    /// Pictures are written once each, after the last page is drawn, at the size their largest placement needs (a sheet
    /// printed fitted to a page counts at its scale): downsampled above the threshold times the target resolution, photos as
    /// JPEG and the rest as Flate or CCITT G4 by <see cref="PdfDocument.Optimize"/>'s rules, and a JPEG already at or under
    /// the target and quality goes in as stored. Unlike <see cref="PdfDocument.Optimize"/>, which keeps an image's stored
    /// encoding unless the new one is 5% smaller, nothing is encoded twice to compare: a photo is written as JPEG without
    /// checking Flate. Then duplicates are merged, fonts subset and empty content removed as the options say
    /// (<see cref="PdfDocument.OptimizeAsDrawn"/>). <see cref="Workbook.ToPdf(SheetPdfOptions?)"/> returns a document whose
    /// <see cref="PdfDocument.LastOptimizeReport"/> says what was done.
    /// </summary>
    public PdfOptimizeOptions? Optimize { get; init; }

    /// <summary>How the PDF is saved: compression, encryption and the like; null for the defaults.</summary>
    public PdfSaveOptions? Save { get; init; }

    /// <summary>Whether the PDF is tagged: asked for, or needed by PDF/UA or an a level of PDF/A.</summary>
    internal bool IsTagged => Tagged || UniversalAccessibility || Conformance is PdfAConformance.PdfA2a or PdfAConformance.PdfA3a;
}

/// <summary>
/// One or more sheets laid out on pages as Excel prints them: the print area, the scale or fit to pages,
/// the page breaks, the repeated titles and the page order give the pages; each draws on any Egami canvas.
/// </summary>
public sealed class SheetPrintLayout
{
    internal SheetPrintLayout(IReadOnlyList<SheetPage> pages, IReadOnlyList<ChartSheetPage> chartPages, SheetFonts fonts)
    {
        Pages = pages;
        ChartPages = chartPages;
        Fonts = fonts;
    }

    /// <summary>The pages, in print order.</summary>
    public IReadOnlyList<SheetPage> Pages { get; }

    /// <summary>The chart sheets' pages, when the whole workbook prints: one each, after <see cref="Pages"/>.</summary>
    public IReadOnlyList<ChartSheetPage> ChartPages { get; }

    /// <summary>The fonts used in place of the ones the cells ask for, each once.</summary>
    public IReadOnlyList<FontSubstitution> FontSubstitutions => Fonts.Substitutions;

    internal SheetFonts Fonts { get; }

    internal static SheetPrintLayout Create(Workbook book, IEnumerable<Worksheet> sheets, SheetPrintOptions? options, string? filePath = null, bool chartSheets = false)
    {
        options ??= SheetPrintOptions.Default;
        SheetFonts fonts = new(book, options.Fonts);
        SheetColors colors = SheetColors.For(book);
        PrintContext context = new(book, fonts, colors, options.PrintTime ?? DateTime.Now, options.FilePath ?? filePath);
        List<SheetPage> pages = [];
        // Pages number on from the sheet before, as Excel numbers a whole workbook, until a sheet sets its own first number.
        int next = 1;
        foreach (Worksheet sheet in sheets)
        {
            SheetPaginator paginator = new(sheet, new SheetGrid(sheet, fonts), options.IgnorePrintAreas, pages.Count);
            int first = sheet.PageSetup.FirstPageNumber ?? next;
            for (int i = 0; i < paginator.Pages.Count; i++)
            {
                pages.Add(new SheetPage(context, paginator, paginator.Pages[i], i, first + i));
                next = first + i + 1;
            }
        }

        List<ChartSheetPage> chartPages = chartSheets
            ? [.. book.ChartSheets.Where(s => s.Visibility == SheetVisibility.Visible && s.Chart is not null).Select(s => new ChartSheetPage(s, book, colors, fonts))]
            : [];
        context.TotalPages = pages.Count + chartPages.Count;
        return new SheetPrintLayout(pages, chartPages, fonts);
    }
}

/// <summary>A chart sheet's printed page: the chart fills the paper inside the sheet's margins.</summary>
public sealed class ChartSheetPage
{
    private readonly Workbook book;
    private readonly SheetColors colors;
    private readonly SheetFonts fonts;
    private readonly (double Left, double Top, double Right, double Bottom) margins;

    internal ChartSheetPage(ChartSheet sheet, Workbook book, SheetColors colors, SheetFonts fonts)
    {
        Sheet = sheet;
        this.book = book;
        this.colors = colors;
        this.fonts = fonts;
        (int? paper, bool portrait, margins) = sheet.ReadPageSetup();
        (double width, double height) = PaperSizes.Get(paper);
        Width = portrait ? Math.Min(width, height) : Math.Max(width, height);
        Height = portrait ? Math.Max(width, height) : Math.Min(width, height);
    }

    /// <summary>The sheet the page prints.</summary>
    public ChartSheet Sheet { get; }

    /// <summary>The page's width in points.</summary>
    public double Width { get; }

    /// <summary>The page's height in points.</summary>
    public double Height { get; }

    /// <summary>Draws the page onto <paramref name="canvas"/> with its top-left corner at the canvas's origin, one canvas unit to the point.</summary>
    public void Draw(Canvas canvas)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (Sheet.Chart is { } chart)
        {
            RectF rect = new((float)margins.Left, (float)margins.Top, (float)Math.Max(Width - margins.Left - margins.Right, 1), (float)Math.Max(Height - margins.Top - margins.Bottom, 1));
            ChartPrinting.Draw(chart, book, canvas, rect, colors, fonts);
        }
    }

    /// <summary>The page drawn on white at <paramref name="dpi"/> dots per inch.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="dpi"/> is not positive.</exception>
    public Raster<Rgba8> Render(double dpi = 96)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dpi);
        double scale = dpi / 72;
        Raster<Rgba8> raster = Raster.Create(Math.Max(1, (int)Math.Ceiling(Width * scale)), Math.Max(1, (int)Math.Ceiling(Height * scale)), new Rgba8(255, 255, 255, 255));
        using RasterCanvas<Rgba8> canvas = new(raster);
        canvas.Scale((float)scale, (float)scale);
        Draw(canvas);
        return raster;
    }
}

/// <summary>A printed page of a sheet: its size, the cells on it, and drawing it.</summary>
public sealed class SheetPage
{
    internal SheetPage(PrintContext context, SheetPaginator paginator, PagePlan plan, int index, int number)
    {
        Context = context;
        Paginator = paginator;
        Plan = plan;
        Index = index;
        Number = number;
    }

    /// <summary>The sheet the page prints.</summary>
    public Worksheet Worksheet => Paginator.Sheet;

    /// <summary>The page's place among the sheet's pages, from 0.</summary>
    public int Index { get; }

    /// <summary>
    /// The page number headers and footers show (<c>&amp;P</c>): the sheet's first page number plus <see cref="Index"/>. A
    /// sheet that sets no first page number carries on from the sheet before it in the same print, or starts at 1. Their count
    /// of pages (<c>&amp;N</c>) is that of the whole print.
    /// </summary>
    public int Number { get; }

    /// <summary>The number of pages the sheet prints.</summary>
    public int PageCount => Paginator.Pages.Count;

    /// <summary>The page's width in points, as the paper and orientation give it.</summary>
    public double Width => Paginator.PageWidth;

    /// <summary>The page's height in points.</summary>
    public double Height => Paginator.PageHeight;

    /// <summary>The scale the cells print at: 1 for 100 %.</summary>
    public double Scale => Paginator.Scale;

    /// <summary>The cells the page prints, without the repeated titles.</summary>
    public RangeAddress Cells => new(Plan.Rows.First, Plan.Columns.First, Plan.Rows.Last, Plan.Columns.Last);

    internal PrintContext Context { get; }

    internal SheetPaginator Paginator { get; }

    internal PagePlan Plan { get; }

    /// <summary>
    /// Draws the page onto <paramref name="canvas"/> with its top-left corner at the canvas's origin, one canvas unit to the
    /// point: any Egami canvas, such as a raster, an SVG or a PDF page.
    /// </summary>
    public void Draw(Canvas canvas)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        new SheetPageRenderer(this, canvas, null).Draw();
    }

    /// <summary>The page drawn on white at <paramref name="dpi"/> dots per inch.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="dpi"/> is not positive.</exception>
    public Raster<Rgba8> Render(double dpi = 96)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dpi);
        double scale = dpi / 72;
        Raster<Rgba8> raster = Raster.Create(Math.Max(1, (int)Math.Ceiling(Width * scale)), Math.Max(1, (int)Math.Ceiling(Height * scale)), new Rgba8(255, 255, 255, 255));
        using RasterCanvas<Rgba8> canvas = new(raster);
        canvas.Scale((float)scale, (float)scale);
        Draw(canvas);
        return raster;
    }
}
