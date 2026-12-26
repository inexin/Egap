using Egami.Ocr;

using Egap.Pdf;
using Egap.Pdf.Ocr;

namespace Egap.Documents.Pdf;

/// <summary>
/// The scanned pages of a PDF read by an OCR engine for the converters from PDF: the text layer goes into a copy of the PDF,
/// which layout analysis then reads as any page with text. The copy lives as long as this does; the PDF given is not changed.
/// </summary>
internal sealed class ScanOcr : IDisposable
{
    private ScanOcr(PdfDocument copy, List<PageDraft> drafts, List<Roles.NoteLink> notes, List<PdfOcrPageReport> failed)
    {
        Document = copy;
        Drafts = drafts;
        Notes = notes;
        Failed = failed;
    }

    /// <summary>The copy of the PDF with the text the engine read on its scanned pages.</summary>
    public PdfDocument Document { get; }

    /// <summary>The pages analysed again from the copy, a page whose scan was read without the scan as a figure.</summary>
    public List<PageDraft> Drafts { get; }

    /// <summary>The note links of the pages analysed again.</summary>
    public List<Roles.NoteLink> Notes { get; }

    /// <summary>The pages the engine failed on or did not read, with why.</summary>
    public List<PdfOcrPageReport> Failed { get; }

    /// <summary>
    /// Reads the scanned pages among <paramref name="drafts"/> with <paramref name="engine"/> and analyses
    /// <paramref name="indices"/> again; null when no page is a scan, so the drafts stand as they are.
    /// </summary>
    public static async Task<ScanOcr?> ReadAsync(PdfDocument document, IReadOnlyList<PageDraft> drafts, IEnumerable<int> indices, PdfLayoutOptions layout,
        IOcrEngine engine, PdfOcrOptions options, CancellationToken cancellationToken)
    {
        List<int> scans = [.. drafts.Where(d => PageScene.ScanOf(d.Content) is not null).Select(d => d.Content.Index).Distinct()];
        if (scans.Count == 0)
        {
            return null;
        }

        using MemoryStream bytes = new();
        document.Save(bytes, new PdfSaveOptions { AllowInvalidatingSignatures = true });
        PdfDocument copy = PdfDocument.Open(bytes.ToArray(), document.Options);
        try
        {
            PdfPageRange scanned = PdfPageRange.Parse(string.Join(",", scans.Select(index => index + 1)));
            // Force: a scan can carry a stamp or page number as text; the engine's words on it are not added twice.
            PdfOcrOptions ocr = options with { Mode = PdfOcrMode.Force, Pages = scanned, PdfA = null, AllowInvalidatingSignatures = true };
            PdfOcrReport report = await PdfOcr.MakeSearchableAsync(copy, engine, ocr, cancellationToken).ConfigureAwait(false);
            HashSet<int> read = [.. report.Pages.Where(p => p.Words > 0).Select(p => p.PageIndex)];
            List<PdfOcrPageReport> failed = [.. report.Pages.Where(p => p.Status is PdfOcrPageStatus.Failed or PdfOcrPageStatus.Skipped)];
            (List<PageDraft> again, List<Roles.NoteLink> notes) = PdfLayoutAnalyzer.Drafts(copy, indices, layout, cancellationToken);
            foreach (PageDraft draft in again.Where(d => read.Contains(d.Content.Index)))
            {
                // The scan itself is the page the text came from, not a figure on it.
                double area = draft.Content.Width * draft.Content.Height;
                draft.Figures.RemoveAll(f => f.Box.Intersect(draft.Content.Bounds).Area >= area * 0.6);
            }

            return new ScanOcr(copy, again, notes, failed);
        }
        catch
        {
            copy.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        Document.Dispose();
    }
}
