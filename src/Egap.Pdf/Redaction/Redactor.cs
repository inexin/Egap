using Egap.Pdf.Objects;

namespace Egap.Pdf.Redaction;

/// <summary>
/// Applies a document's redaction annotations (Phase 5 design Q9): on each page with any, the content and the forms it
/// draws lose what the areas cover, and the redaction annotations are deleted. The document can then only be saved whole
/// with unused objects dropped, so nothing redacted survives in an earlier revision or an orphaned object.
/// </summary>
internal static class Redactor
{
    /// <summary>Applies the redaction annotations <paramref name="which"/> chooses, all of them when it is null.</summary>
    public static PdfRedactionResult Apply(PdfDocument document, PdfRedactionOptions options, Func<PdfRedactAnnotation, bool>? which = null)
    {
        // Refused before anything is changed, as rendering would refuse it part way through.
        if (options.RasterizeDpi is double resolution && !(resolution > 0 && double.IsFinite(resolution)))
        {
            throw new ArgumentOutOfRangeException(nameof(options), resolution, "The resolution to rasterize at must be a positive number.");
        }

        // Text drawn since the last save needs its font subsets written, so its glyphs' widths are known.
        document.WrittenResources.Finish();
        RedactionCounters counters = new();
        int applied = 0;

        for (int i = 0; i < document.Pages.Count; i++)
        {
            PdfPage page = document.Pages[i];
            List<PdfRedactAnnotation> redactions = [.. page.Annotations.OfType<PdfRedactAnnotation>().Where(r => which is null || which(r))];
            if (redactions.Count == 0)
            {
                continue;
            }

            // Before anything changes, so a document left part way through is still saved whole.
            if (applied == 0)
            {
                document.MarkRedacted();
                SourceCopy.Remove(document);
            }

            List<(PdfRectangle Area, PdfRgbColor? Fill)> marked = [.. redactions.SelectMany(r => Areas(r).Select(a => (a, r.InteriorColor))).Where(m => m.a.Width > 0 && m.a.Height > 0)];
            List<PdfRectangle> areas = [.. marked.Select(m => m.Area)];
            HashSet<PdfObject> used = new(ReferenceEqualityComparer.Instance);
            counters.Page = page.Dictionary;
            if (areas.Count > 0)
            {
                Redact(document, page, new ContentRedactor(document, areas, [.. marked.Select(m => m.Fill)], options, counters), used, counters.Names);

                // Annotations under an area go with what they cover.
                foreach (PdfAnnotation annotation in page.Annotations.Where(a => a is not PdfRedactAnnotation && areas.Any(area => ContentRedactor.Overlaps(area, a.Rectangle))).ToList())
                {
                    if (AnnotationRemoval.Remove(page, annotation, counters))
                    {
                        counters.Annotations++;
                    }
                }
            }

            foreach (PdfRedactAnnotation redaction in redactions)
            {
                counters.Removed.Add(redaction.Dictionary);
                page.Annotations.Remove(redaction);
                applied++;
            }

            Overlay.Draw(page, redactions);
            if (options.RasterizeDpi is double dpi)
            {
                Rasterize(page, dpi);

                // Every page redacted is rasterized, so none of the copies noted is drawn any more.
                counters.ForgetCopies();
            }

            Prune(page, used, counters);
        }

        if (applied > 0)
        {
            Finish(document, counters);
        }

        return new PdfRedactionResult(applied, counters.Glyphs, counters.Paths, counters.Images, counters.Forms, counters.Annotations);
    }

    /// <summary>
    /// Removes what the areas cover from a page's content and the forms it draws, as applying redaction annotations does,
    /// without touching the page's annotations or drawing overlays; the document must then be saved whole.
    /// </summary>
    public static void RedactContent(PdfDocument document, PdfPage page, IReadOnlyList<PdfRectangle> areas, PdfRedactionOptions options, TextEdit? edit = null)
    {
        if (areas.Count == 0)
        {
            return;
        }

        document.WrittenResources.Finish();
        document.MarkRedacted();
        RedactionCounters counters = new() { Page = page.Dictionary };
        HashSet<PdfObject> used = new(ReferenceEqualityComparer.Instance);
        Redact(document, page, new ContentRedactor(document, areas, [.. areas.Select(_ => (PdfRgbColor?)null)], options, counters) { Edit = edit }, used, counters.Names);
        Prune(page, used, counters);
        Finish(document, counters);
    }

    /// <summary>Redacts one page's content, noting in <paramref name="used"/> what it used before.</summary>
    private static void Redact(PdfDocument document, PdfPage page, ContentRedactor redactor, HashSet<PdfObject> used, ContentGraph.NameCache names)
    {
        PdfDictionary resources = Pages.PageDrawing.OwnResources(page);
        PdfContent content = page.GetContent();
        ContentGraph.Use(content, resources, used, names);
        if (redactor.Redact(content, resources, new PdfGraphicsState(PdfMatrix.Identity), page.Dictionary, 0) is PdfContent redacted)
        {
            page.SetContent(redacted);
        }

        // Both show the page as it was.
        page.Dictionary.Remove("Thumb");
        page.Dictionary.Remove("PieceInfo");
    }

    /// <summary>Takes out of the page's resources what its content used and no longer does.</summary>
    private static void Prune(PdfPage page, HashSet<PdfObject> used, RedactionCounters counters)
    {
        if (used.Count == 0)
        {
            return;
        }

        ContentGraph.Prune(Pages.PageDrawing.OwnResources(page), page.GetContent(), used, counters.Candidates, counters.Names);
    }

    /// <summary>What reaches across pages once they are all redacted: the structure tree, removed annotations and resources.</summary>
    private static void Finish(PdfDocument document, RedactionCounters counters)
    {
        StructureCleanup.Apply(document, counters);
        AnnotationRemoval.Empty(document, counters);
        ContentGraph.Sweep(document, counters.Candidates);

        // Said last: a strict document throws here, with the redaction done.
        if (counters.PastReadLimit)
        {
            document.Log.Add(PdfWarningCode.MalformedContent, "Content over a read limit could not be redacted and was removed or emptied whole.");
        }

        if (counters.PastBudget)
        {
            document.Log.Add(PdfWarningCode.MalformedContent, "Forms or pattern cells drawn again and again were removed whole past the limit of what redaction reads again.");
        }
    }

    /// <summary>
    /// The most cautious redaction (design Q9's extra): the page, already redacted and overlaid, is rendered and its content
    /// replaced by that one image, so no text or vector data of the page remains.
    /// </summary>
    private static void Rasterize(PdfPage page, double dpi)
    {
        // The annotations that remain stay annotations, so the image holds the page content alone.
        using Egami.Raster<Egami.Pixels.Rgba8> raster = page.Render(new PdfRenderOptions { Dpi = dpi, Annotations = PdfAnnotationRendering.None });
        page.SetContent(new PdfContent());
        page.Resources = new PdfDictionary();
        using PdfCanvas canvas = new(page);
        canvas.DrawImage(raster, new Egami.Drawing.RectF(0, 0, canvas.Width, canvas.Height));
    }

    /// <summary>The areas a redaction annotation marks: each quadrilateral's bounding box, or its rectangle when it has none.</summary>
    internal static IEnumerable<PdfRectangle> Areas(PdfRedactAnnotation redaction)
    {
        IReadOnlyList<PdfPoint> quads = redaction.QuadPoints;
        if (quads.Count >= 4)
        {
            for (int i = 0; i + 3 < quads.Count; i += 4)
            {
                double left = Math.Min(Math.Min(quads[i].X, quads[i + 1].X), Math.Min(quads[i + 2].X, quads[i + 3].X));
                double right = Math.Max(Math.Max(quads[i].X, quads[i + 1].X), Math.Max(quads[i + 2].X, quads[i + 3].X));
                double bottom = Math.Min(Math.Min(quads[i].Y, quads[i + 1].Y), Math.Min(quads[i + 2].Y, quads[i + 3].Y));
                double top = Math.Max(Math.Max(quads[i].Y, quads[i + 1].Y), Math.Max(quads[i + 2].Y, quads[i + 3].Y));
                yield return new PdfRectangle(left, bottom, right, top);
            }

            yield break;
        }

        yield return redaction.Rectangle;
    }
}
