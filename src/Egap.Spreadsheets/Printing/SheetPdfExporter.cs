using System.Globalization;

using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Spreadsheets.Printing;

/// <summary>
/// Writes laid-out sheets to a new PDF: a page per printed page, drawn through the PDF canvas, and for a
/// tagged PDF a structure tree built before drawing: a section per sheet, a table per print range with a row per printed row
/// that has text and a cell per cell with text (a header cell in the title rows, spans for merged ranges), and a figure per
/// picture with its alternative text. What repeats (titles on later pages) and what decorates is an artifact.
/// </summary>
internal sealed class SheetPdfExporter : IPageTagger
{
    private readonly SheetPrintLayout layout;
    private readonly SheetPdfOptions options;
    private readonly Dictionary<(Worksheet Sheet, int Row, int Column), PdfStructureElement> cells = [];
    private readonly HashSet<(Worksheet Sheet, int Row, int Column)> drawn = [];
    private readonly Dictionary<ChartSheetPage, PdfStructureElement> chartFigures = [];
    private readonly Dictionary<SheetDrawing, (PdfStructureElement Section, PdfStructureElement Figure)> figures = [];
    private readonly HashSet<SheetDrawing> figuresDrawn = [];
    private readonly HashSet<SheetDrawing> reported = [];
    private readonly Egap.Documents.WarningCollector warnings = new();
    private PdfCanvas? canvas;

    public SheetPdfExporter(SheetPrintLayout layout, SheetPdfOptions options)
    {
        this.layout = layout;
        this.options = options;
    }

    public PdfDocument Export(Workbook book, string? title, bool measure = true)
    {
        PdfDocument pdf = PdfDocument.Create(new PdfCreateOptions { Conformance = options.Conformance, UniversalAccessibility = options.UniversalAccessibility });
        try
        {
            if (options.Optimize is { } optimize)
            {
                pdf.OptimizeAsDrawn(optimize);
            }

            string? language = options.Language ?? (book.Culture.Equals(CultureInfo.InvariantCulture) ? null : book.Culture.Name);
            if (options.UniversalAccessibility && string.IsNullOrEmpty(language))
            {
                language = "en-US";
            }

            if (options.IsTagged)
            {
                BuildStructure(pdf, language);
            }

            int total = layout.Pages.Count + layout.ChartPages.Count;
            IReadOnlyList<int> written = options.Pages is null || total == 0 ? [.. Enumerable.Range(0, total)] : [.. options.Pages.Resolve(total).Distinct()];
            if (written.Count == 0 && total > 0)
            {
                throw new ArgumentException($"The page range '{options.Pages}' chooses none of the {total} printed pages.");
            }

            foreach (int index in written)
            {
                if (index < layout.Pages.Count)
                {
                    DrawSheetPage(pdf, layout.Pages[index]);
                }
                else
                {
                    DrawChartPage(pdf, layout.ChartPages[index - layout.Pages.Count]);
                }
            }

            // A picture that could not be drawn leaves no figure without content.
            foreach ((SheetDrawing drawing, (PdfStructureElement section, PdfStructureElement figure)) in figures)
            {
                if (!figuresDrawn.Contains(drawing))
                {
                    section.Remove(figure);
                }
            }

            if (options.OnWarning is { } warn)
            {
                foreach (Egap.Documents.ConversionWarning warning in warnings.ToList())
                {
                    warn(warning);
                }
            }

            if (written.Count != total)
            {
                // Labels give each page its place in the whole print, so a viewer shows the numbers print preview does.
                for (int i = 0; i < written.Count; i++)
                {
                    if (i == 0 || written[i] != written[i - 1] + 1)
                    {
                        pdf.Pages.SetLabelRange(new PdfPageLabelRange(i, PdfPageLabelStyle.Arabic, null, written[i] + 1));
                    }
                }

                if (options.IsTagged)
                {
                    ExportPages.RemoveEmptyElements(pdf);
                }
            }

            if (layout.Pages.Count == 0 && layout.ChartPages.Count == 0)
            {
                // Nothing to print still makes a valid file: one empty page of the first sheet's paper.
                (double width, double height) = PaperSizes.Get(book.Worksheets.Count > 0 ? book.Worksheets[0].PageSetup.PaperSize : null);
                pdf.Pages.AddBlank(new PdfRectangle(0, 0, width, height));
            }

            PdfMetadata metadata = pdf.Metadata;
            metadata.Title = options.Title ?? title ?? (book.Worksheets.Count > 0 ? book.Worksheets[0].Name : null);
            metadata.Creator = "Egap.Spreadsheets";
            if (!string.IsNullOrWhiteSpace(language))
            {
                pdf.Catalog["Lang"] = PdfString.FromText(language);
            }

            ExportPages.Stamp(pdf, options.Stamps, options.Conformance, options.UniversalAccessibility,
                () => layout.Fonts.Font(layout.Fonts.NormalFont.Name, false, false, 10).Typeface,
                stamp => options.OnWarning?.Invoke(new Egap.Documents.ConversionWarning(Egap.Documents.ConversionWarningKind.StampDrawnOpaque,
                    string.Create(CultureInfo.InvariantCulture, $"PDF/A-1 has no transparency: {(stamp.Template is null ? "a stamp" : $"the stamp \"{stamp.Template}\"")} is drawn opaque, its colour lightened as at opacity {stamp.Opacity:0.##}."), 1)));

            if (pdf.OptimizingAsDrawn is not null)
            {
                pdf.FinishOptimize(measure);
            }

            return pdf;
        }
        catch
        {
            pdf.Dispose();
            throw;
        }
    }

    private void DrawSheetPage(PdfDocument pdf, SheetPage page)
    {
        PdfPage pdfPage = pdf.Pages.AddBlank(new PdfRectangle(0, 0, page.Width, page.Height));
        using PdfCanvas pageCanvas = new(pdfPage);
        canvas = pageCanvas;
        new SheetPageRenderer(page, pageCanvas, options.IsTagged ? this : null, Report).Draw();
        canvas = null;
        if (options.IsTagged)
        {
            pdfPage.Dictionary["Tabs"] = PdfName.Get("S");
        }
    }

    private void Report(SheetDrawing drawing, Egap.Documents.ConversionWarningKind kind, string message)
    {
        // Once for a drawing, however many pages show it.
        if (reported.Add(drawing))
        {
            warnings.Add(kind, message);
        }
    }

    private void DrawChartPage(PdfDocument pdf, ChartSheetPage page)
    {
        PdfPage pdfPage = pdf.Pages.AddBlank(new PdfRectangle(0, 0, page.Width, page.Height));
        using PdfCanvas pageCanvas = new(pdfPage);
        if (options.IsTagged && chartFigures.TryGetValue(page, out PdfStructureElement? figure))
        {
            pageCanvas.BeginTag(figure);
            page.Draw(pageCanvas);
            pageCanvas.EndTag();
            pdfPage.Dictionary["Tabs"] = PdfName.Get("S");
        }
        else
        {
            page.Draw(pageCanvas);
        }
    }

    /// <summary>The structure tree in reading order: sheet by sheet, range by range, row by row, cell by cell.</summary>
    private void BuildStructure(PdfDocument pdf, string? language)
    {
        PdfStructureElement root = pdf.Structure.Add(PdfStructureType.Document);
        if (!string.IsNullOrWhiteSpace(language))
        {
            root.Language = language;
        }

        foreach (IGrouping<Worksheet, SheetPage> pages in layout.Pages.GroupBy(p => p.Worksheet))
        {
            Worksheet sheet = pages.Key;
            SheetPaginator paginator = pages.First().Paginator;
            SheetGrid grid = paginator.Grid;
            PdfStructureElement section = root.Add(PdfStructureType.Sect);
            section.Dictionary["T"] = PdfString.FromText(sheet.Name);
            foreach (RangeAddress area in paginator.Areas)
            {
                PdfStructureElement table = section.Add(PdfStructureType.Table);
                SortedDictionary<int, SortedDictionary<int, RangeAddress?>> rows = [];
                foreach ((int r, int c) in sheet.Store.Occupied(area))
                {
                    if (sheet.GetValue(r, c).IsEmpty || grid.Row(r) <= 0 || grid.Column(c) <= 0)
                    {
                        continue;
                    }

                    RangeAddress? merged = sheet.MergedCells.Find(new CellAddress(r, c));
                    if (merged is { } m && (m.First.Row != r || m.First.Column != c))
                    {
                        continue;
                    }

                    if (!rows.TryGetValue(r, out SortedDictionary<int, RangeAddress?>? row))
                    {
                        rows[r] = row = [];
                    }

                    row[c] = merged;
                }

                foreach ((int r, SortedDictionary<int, RangeAddress?> row) in rows)
                {
                    PdfStructureElement tr = table.Add(PdfStructureType.TR);
                    bool header = paginator.TitleRows is { } titles && r >= titles.First && r <= titles.Last;
                    foreach ((int c, RangeAddress? merged) in row)
                    {
                        PdfStructureElement cell = tr.Add(header ? PdfStructureType.TH : PdfStructureType.TD);
                        if (header)
                        {
                            PdfDictionary scope = [];
                            scope.Set("Scope", PdfName.Get("Column"));
                            cell.AddAttributes("Table", scope);
                        }

                        if (merged is { } m && (m.RowCount > 1 || m.ColumnCount > 1))
                        {
                            PdfDictionary spans = [];
                            spans.Set("RowSpan", m.RowCount);
                            spans.Set("ColSpan", m.ColumnCount);
                            cell.AddAttributes("Table", spans);
                        }

                        cells[(sheet, r, c)] = cell;
                    }
                }

                if (rows.Count == 0)
                {
                    section.Remove(table);
                }
            }

            foreach (SheetDrawing drawing in sheet.Drawings)
            {
                if (!DrawingParts.Prints(drawing) || AlternateText(drawing) is not { } alternate)
                {
                    continue;
                }

                PdfStructureElement figure = section.Add(PdfStructureType.Figure);
                figure.AlternateText = alternate;
                figures[drawing] = (section, figure);
            }
        }

        foreach (ChartSheetPage page in layout.ChartPages)
        {
            PdfStructureElement section = root.Add(PdfStructureType.Sect);
            section.Dictionary["T"] = PdfString.FromText(page.Sheet.Name);
            PdfStructureElement figure = section.Add(PdfStructureType.Figure);
            figure.AlternateText = page.Sheet.Name;
            chartFigures[page] = figure;
        }
    }

    /// <summary>What a drawing's figure reads as, or null when it prints nothing.</summary>
    private static string? AlternateText(SheetDrawing drawing)
    {
        string? own = string.IsNullOrWhiteSpace(drawing.Description) ? null : drawing.Description;
        return drawing.Kind switch
        {
            SheetDrawingKind.Picture when drawing.ImageData is not null => own ?? (drawing.Name.Length > 0 ? drawing.Name : "Picture"),
            SheetDrawingKind.Chart when drawing.Chart is not null => own ?? (drawing.Name.Length > 0 ? drawing.Name : "Picture"),
            // A slicer reads as its caption and the items it has selected.
            SheetDrawingKind.Slicer when drawing.Slicer is { } slicer => own ?? $"Slicer {slicer.Caption}: {string.Join(", ", slicer.SelectedItems)}",
            // A shape reads as the text it prints.
            SheetDrawingKind.Shape when DrawingParts.Text(drawing) is not null => own ?? drawing.Text,
            _ => null,
        };
    }

    public void BeginArtifact() => canvas!.BeginArtifact();

    public void BeginCell(SheetPage page, int row, int column, RangeAddress? merged)
    {
        (Worksheet, int, int) key = (page.Worksheet, row, column);
        if (cells.TryGetValue(key, out PdfStructureElement? element) && drawn.Add(key))
        {
            canvas!.BeginTag(element);
        }
        else
        {
            canvas!.BeginArtifact();
        }
    }

    public void BeginFigure(SheetPage page, SheetDrawing drawing)
    {
        if (figures.TryGetValue(drawing, out (PdfStructureElement Section, PdfStructureElement Figure) figure))
        {
            figuresDrawn.Add(drawing);
            canvas!.BeginTag(figure.Figure);
        }
        else
        {
            canvas!.BeginArtifact();
        }
    }

    public void End() => canvas!.EndTag();
}
