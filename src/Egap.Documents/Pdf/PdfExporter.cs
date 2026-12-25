using System.Text;

using Egap.Documents.Layout;
using Egap.Pdf;

namespace Egap.Documents.Pdf;

/// <summary>One export of a layout to a new PDF (Build Plan task 22).</summary>
internal sealed class PdfExporter(DocumentLayout layout, PdfExportOptions options, bool measure = true, CancellationToken cancellationToken = default)
{
    private readonly Document document = layout.Document;
    private readonly List<PdfPage> pages = [];
    private readonly Dictionary<PageLayout, PdfPage> pageOf = [];
    private PdfDocument pdf = null!;
    private PdfTagger? tagger;
    private MarginPane? margin;

    public PdfDocument Export()
    {
        pdf = PdfDocument.Create(new PdfCreateOptions { Conformance = options.Conformance, UniversalAccessibility = options.UniversalAccessibility });
        try
        {
            if (options.Optimize is { } optimize)
            {
                pdf.OptimizeAsDrawn(optimize);
            }

            string? language = options.Language ?? document.Styles.DefaultRunFormat.Language;
            if (options.IsTagged)
            {
                tagger = new PdfTagger(pdf, document, language);
            }

            // Comments in the margin and tracked changes in balloons share one pane beside the page, as Word prints them.
            if (options.Comments == PdfCommentMode.Margin || layout.Pages.Any(p => p.Balloons != RevisionBalloons.Inline))
            {
                if (options.FormFields)
                {
                    throw new ArgumentException("Form fields cannot be written with comments in the margin or revision balloons: the fields would not follow the scaled page.", nameof(options));
                }

                margin = new MarginPane(layout, options.Layout, tagger, options.Comments == PdfCommentMode.Margin, options.IncludeResolvedComments, cancellationToken: cancellationToken) { DrawPageColor = options.DrawPageColor };
            }

            IReadOnlyList<PageLayout> written = WrittenPages();
            PdfTargets.Export export = new(pdf, document, options.Conformance, options.IsTagged, options.PdfPictures, options.PdfPictureDpi,
                options.Layout?.OnWarning ?? document.DefaultLayoutOptions?.OnWarning, options.KeepGeoReference);
            CancellationToken outer = PageDrawing.Cancellation;
            PageDrawing.Cancellation = cancellationToken;
            try
            {
                foreach (PageLayout page in written)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    DrawPage(page, export);
                }
            }
            finally
            {
                PageDrawing.Cancellation = outer;
            }

            cancellationToken.ThrowIfCancellationRequested();
            margin?.AddOverflow(pdf);

            if (options.FormFields)
            {
                FormFieldExport.Add(layout, pdf, pageOf);
            }

            PictureDrawers.AddPlacedAnnotations(export, options.Links, tagger is null ? null : tagger.TagPlaced);

            WriteMetadata(language);
            if (options.EmbedSource)
            {
                HybridPdf.Embed(pdf, document, options.Conformance);
            }

            EmbedAttachments();

            Dictionary<string, PdfDestination> bookmarks = Bookmarks();
            if (options.NamedDestinations)
            {
                foreach ((string name, PdfDestination destination) in bookmarks)
                {
                    pdf.NamedDestinations.Set(name, destination);
                }
            }

            if (options.Links)
            {
                AddLinks(bookmarks);
            }

            if (options.Comments == PdfCommentMode.Annotations)
            {
                new CommentExport(layout, pageOf, tagger, options.IncludeResolvedComments, margin is null ? null : margin.Map, cancellationToken).Write();
            }

            if (written.Count != layout.Pages.Count)
            {
                WritePageLabels(written);
                if (tagger is not null)
                {
                    ExportPages.RemoveEmptyElements(pdf);
                }
            }

            switch (options.Outline)
            {
                case OutlineFrom.Headings when document.Outline is { Count: > 0 } outline:
                    OutlineFromEntries(outline, pdf.Outline, bookmarks);
                    break;
                case OutlineFrom.Headings:
                    OutlineFromHeadings();
                    break;
                case OutlineFrom.Bookmarks:
                    foreach ((string name, PdfDestination destination) in bookmarks.Where(b => !b.Key.StartsWith('_')))
                    {
                        pdf.Outline.Add(name, destination);
                    }

                    break;
            }

            // Stamps go on the drawn pages first, so the optimizer's other passes see them too.
            AddStamps();

            if (pdf.OptimizingAsDrawn is not null)
            {
                pdf.FinishOptimize(measure);
            }

            // Last, so the digest is of the pages as they are written.
            if (options.EmbedSource)
            {
                HybridPdf.Seal(pdf);
            }

            return pdf;
        }
        catch
        {
            pdf.Dispose();
            throw;
        }
    }

    /// <summary>Draws one laid-out page on a new PDF page.</summary>
    private void DrawPage(PageLayout page, PdfTargets.Export export)
    {
        PdfPage pdfPage = pdf.Pages.AddBlank(new PdfRectangle(0, 0, page.Width, page.Height));
        pages.Add(pdfPage);
        pageOf[page] = pdfPage;
        PdfTargets.Add(pdfPage, export, page.Index);
        using (PdfCanvas canvas = new(pdfPage))
        {
            if (margin is not null)
            {
                margin.DrawPage(page, canvas, tagger?.ObserverFor(canvas));
            }
            else
            {
                page.Draw(canvas, tagger?.ObserverFor(canvas), page.DrawPageColor && options.DrawPageColor);
            }
        }

        // A page laid out turned is shown turned back: anticlockwise by its turn, which /Rotate counts clockwise. It is set
        // once the page is drawn, in the laid-out page's own space.
        if (page.Section.PageTurn != 0)
        {
            pdfPage.Rotate = 360 - page.Section.PageTurn;
        }
    }

    /// <summary>The laid-out pages the PDF gets: those <see cref="PdfExportOptions.Pages"/> chooses, less inserted blank pages when asked.</summary>
    private IReadOnlyList<PageLayout> WrittenPages()
    {
        if (options.Pages is null && options.BlankPages == BlankPageMode.Keep)
        {
            return layout.Pages;
        }

        IEnumerable<PageLayout> chosen = options.Pages is null ? layout.Pages : options.Pages.Resolve(layout.Pages.Count).Distinct().Select(i => layout.Pages[i]);
        if (options.BlankPages == BlankPageMode.Omit)
        {
            chosen = chosen.Where(p => !p.IsInserted);
        }

        List<PageLayout> written = [.. chosen];
        return written.Count > 0 ? written : throw new ArgumentException($"The page range '{options.Pages}' chooses none of the document's {layout.Pages.Count} pages.", nameof(options));
    }

    /// <summary>
    /// Page labels (ISO 32000-2 12.4.2) that give each written page its printed number, so a viewer shows the numbers the
    /// pages carry when some were left out.
    /// </summary>
    private void WritePageLabels(IReadOnlyList<PageLayout> written)
    {
        PdfPageLabelStyle? lastStyle = null;
        int lastValue = 0;
        for (int i = 0; i < written.Count; i++)
        {
            PageLayout page = written[i];
            PdfPageLabelStyle? style = page.NumberValue < 1 ? null : page.NumberStyle switch
            {
                NumberStyle.Decimal => PdfPageLabelStyle.Arabic,
                NumberStyle.UpperRoman => PdfPageLabelStyle.UpperRoman,
                NumberStyle.LowerRoman => PdfPageLabelStyle.LowerRoman,
                NumberStyle.UpperLetter => PdfPageLabelStyle.UpperLetters,
                NumberStyle.LowerLetter => PdfPageLabelStyle.LowerLetters,
                _ => null,
            };
            if (style is null)
            {
                // A number style labels cannot count in (ordinals, words, zero-padded) gets the printed number as its own label.
                pdf.Pages.SetLabelRange(new PdfPageLabelRange(i, PdfPageLabelStyle.None, page.Number));
            }
            else if (style != lastStyle || page.NumberValue != lastValue + 1)
            {
                pdf.Pages.SetLabelRange(new PdfPageLabelRange(i, style.Value, null, page.NumberValue));
            }

            lastStyle = style;
            lastValue = page.NumberValue;
        }
    }

    /// <summary>Applies <see cref="PdfExportOptions.Stamps"/>, warning of each stamp PDF/A-1 makes opaque.</summary>
    private void AddStamps()
    {
        ExportPages.Stamp(pdf, options.Stamps, options.Conformance, options.UniversalAccessibility,
            () => new FontProvider(document, options.Layout?.Fonts ?? document.DefaultLayoutOptions?.Fonts).Resolve(null, default).Typeface,
            stamp =>
            {
                string what = stamp.Template is null ? "a stamp" : $"the stamp \"{stamp.Template}\"";
                (options.Layout?.OnWarning ?? document.DefaultLayoutOptions?.OnWarning)?.Invoke(new LayoutWarning(LayoutWarningKind.StampDrawnOpaque,
                    string.Create(System.Globalization.CultureInfo.InvariantCulture, $"PDF/A-1 has no transparency: {what} is drawn opaque, its colour lightened as at opacity {stamp.Opacity:0.##}."), document, 0));
            });
    }

    private void WriteMetadata(string? language)
    {
        DocumentProperties properties = document.Properties;
        PdfMetadata metadata = pdf.Metadata;
        metadata.Title = Clean(properties.Title);
        metadata.Author = Clean(properties.Author);
        metadata.Subject = Clean(properties.Subject);
        metadata.Keywords = Clean(properties.Keywords);
        metadata.Creator = "Egap.Documents";
        metadata.CreationDate = properties.Created;
        metadata.ModificationDate = properties.Saved;
        if (!string.IsNullOrWhiteSpace(language))
        {
            pdf.Catalog["Lang"] = PdfString.FromText(language);
        }

        static string? Clean(string? text)
        {
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }
    }

    /// <summary>Each bookmark's destination: the top of the first line of the paragraph it starts in.</summary>
    private Dictionary<string, PdfDestination> Bookmarks()
    {
        Dictionary<string, PdfDestination> destinations = new(StringComparer.Ordinal);
        foreach (BookmarkStart bookmark in document.Descendants<BookmarkStart>())
        {
            if (!destinations.ContainsKey(bookmark.Name) && bookmark.Ancestors().OfType<Paragraph>().FirstOrDefault() is { } paragraph
                && Destination(paragraph) is { } destination)
            {
                destinations[bookmark.Name] = destination;
            }
        }

        return destinations;
    }

    private PdfDestination? Destination(Paragraph paragraph)
    {
        foreach ((PageLayout page, LayoutBox box) in layout.FindBoxes(paragraph))
        {
            if (box is LineBox line)
            {
                if (!pageOf.TryGetValue(page, out PdfPage? pdfPage))
                {
                    // The paragraph starts on a page left out of the PDF.
                    return null;
                }

                LayoutRect at = margin is null ? line.Bounds : margin.Map(page, line.Bounds);
                return PdfDestination.ToPage(pdfPage, PdfDestinationFit.Xyz) with { Left = at.X, Top = page.Height - at.Y };
            }
        }

        return null;
    }

    private void AddLinks(Dictionary<string, PdfDestination> bookmarks)
    {
        foreach (Hyperlink link in document.Descendants<Hyperlink>())
        {
            if (Action(link.Address, link.Anchor, bookmarks) is { } action)
            {
                AddLink(link, layout.GetTextRects(link), action, link.Tooltip ?? link.Address ?? link.Anchor);
            }
        }

        // Word writes table of contents entries and many links as HYPERLINK fields.
        foreach (Field field in document.GetFields().Where(f => f.Kind == FieldKind.Hyperlink))
        {
            (string? address, string? anchor) = ParseHyperlink(field.Code);
            if (Action(address, anchor, bookmarks) is { } action)
            {
                List<PageRect> rects = [.. field.ResultNodes.OfType<Inline>().SelectMany(layout.GetTextRects)];
                AddLink(field.Start, Merge(rects), action, address ?? anchor);
            }
        }
    }

    private Func<PdfAction>? Action(string? address, string? anchor, Dictionary<string, PdfDestination> bookmarks)
    {
        if (!string.IsNullOrEmpty(address))
        {
            string uri = string.IsNullOrEmpty(anchor) ? address : address + "#" + anchor;
            return () => new PdfUriAction(uri);
        }

        if (!string.IsNullOrEmpty(anchor) && bookmarks.TryGetValue(anchor, out PdfDestination? destination))
        {
            return options.NamedDestinations ? () => new PdfGoToAction(anchor) : () => new PdfGoToAction(destination);
        }

        return null;
    }

    private void AddLink(Inline node, IReadOnlyList<PageRect> rects, Func<PdfAction> action, string? description)
    {
        foreach (PageRect rect in rects)
        {
            if (rect.Bounds.Width <= 0 || !pageOf.ContainsKey(rect.Page))
            {
                continue;
            }

            PdfPage page = pageOf[rect.Page];
            double height = rect.Page.Height;
            LayoutRect b = margin is null ? rect.Bounds : margin.Map(rect.Page, rect.Bounds);
            // Each annotation gets its own action dictionary: a PDF object lives in one container.
            PdfLinkAnnotation annotation = new(new PdfRectangle(b.X, height - b.Bottom, b.Right, height - b.Y), action())
            {
                BorderWidth = 0,
                Contents = description,
            };
            page.Annotations.Add(annotation);
            tagger?.TagLink(node, page, annotation);
        }
    }

    /// <summary>Rectangles side by side on one line (a field's result runs) joined into one.</summary>
    private static List<PageRect> Merge(List<PageRect> rects)
    {
        List<PageRect> merged = [];
        foreach (PageRect rect in rects)
        {
            if (merged.Count > 0 && merged[^1] is { } last && last.Page == rect.Page && Math.Abs(last.Bounds.Y - rect.Bounds.Y) < 0.5
                && rect.Bounds.X <= last.Bounds.Right + 0.5 && rect.Bounds.Right >= last.Bounds.X - 0.5)
            {
                double x = Math.Min(last.Bounds.X, rect.Bounds.X);
                double right = Math.Max(last.Bounds.Right, rect.Bounds.Right);
                merged[^1] = last with { Bounds = new LayoutRect(x, last.Bounds.Y, right - x, Math.Max(last.Bounds.Height, rect.Bounds.Height)) };
            }
            else
            {
                merged.Add(rect);
            }
        }

        return merged;
    }

    /// <summary>The address and the <c>\l</c> location of a HYPERLINK field's code.</summary>
    internal static (string? Address, string? Anchor) ParseHyperlink(string code)
    {
        List<string> words = [];
        StringBuilder word = new();
        bool quoted = false;
        bool any = false;
        foreach (char c in code)
        {
            if (c == '"')
            {
                quoted = !quoted;
                any = true;
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                Flush();
            }
            else
            {
                word.Append(c);
                any = true;
            }
        }

        Flush();
        string? address = null;
        string? anchor = null;
        for (int i = 1; i < words.Count; i++)
        {
            if (words[i].Equals("\\l", StringComparison.OrdinalIgnoreCase) && i + 1 < words.Count)
            {
                anchor = words[++i];
            }
            else if (words[i].StartsWith('\\'))
            {
                // \o, \t and \n take an argument or none; only \o and \t's arguments are skipped.
                if (words[i] is "\\o" or "\\t" or "\\O" or "\\T")
                {
                    i++;
                }
            }
            else
            {
                address ??= words[i];
            }
        }

        return (address, anchor);

        void Flush()
        {
            if (any)
            {
                words.Add(word.ToString());
            }

            word.Clear();
            any = false;
        }
    }

    /// <summary>The document's own outline (an XSL-FO bookmark tree), each entry going to the bookmark it names.</summary>
    private static void OutlineFromEntries(IReadOnlyList<XslFo.OutlineEntry> entries, PdfOutlineNode parent, Dictionary<string, PdfDestination> bookmarks)
    {
        foreach (XslFo.OutlineEntry entry in entries)
        {
            PdfOutlineItem item = parent.Add(entry.Title, entry.Bookmark is { } name ? bookmarks.GetValueOrDefault(name) : null);
            OutlineFromEntries(entry.Children, item, bookmarks);
            if (entry.Children.Count > 0)
            {
                item.IsOpen = entry.Open;
            }
        }
    }

    private void OutlineFromHeadings()
    {
        Stack<(int Level, PdfOutlineNode Node)> open = new();
        foreach (Paragraph paragraph in document.Descendants<Paragraph>())
        {
            int level = paragraph.GetEffectiveFormat().OutlineLevel;
            if (level >= 9 || !paragraph.Ancestors().OfType<Body>().Any() || Destination(paragraph) is not { } destination)
            {
                continue;
            }

            string title = Title(paragraph);
            if (title.Length == 0)
            {
                continue;
            }

            while (open.Count > 0 && open.Peek().Level >= level)
            {
                open.Pop();
            }

            PdfOutlineNode parent = open.Count > 0 ? open.Peek().Node : pdf.Outline;
            open.Push((level, parent.Add(title, destination)));
        }
    }

    /// <summary>A heading's text as laid out (list label and field results included), on one line.</summary>
    private string Title(Paragraph paragraph)
    {
        StringBuilder text = new();
        foreach ((_, LayoutBox box) in layout.FindBoxes(paragraph))
        {
            if (box is LineBox line)
            {
                text.Append(line.Text).Append(' ');
            }
        }

        StringBuilder title = new(text.Length);
        bool space = false;
        foreach (char c in text.ToString())
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                space = title.Length > 0;
            }
            else
            {
                if (space)
                {
                    title.Append(' ');
                    space = false;
                }

                title.Append(c);
            }
        }

        return title.ToString();
    }

    /// <summary>
    /// Embeds the document's <see cref="Document.Attachments"/>: as associated files of the document (relationship Data) in
    /// PDF/A-3 and PDF/A-4f, as plain embedded files without PDF/A; a part that allows no such file leaves each out with a
    /// warning.
    /// </summary>
    private void EmbedAttachments()
    {
        HashSet<string> names = new(pdf.Attachments.Select(a => a.Name), StringComparer.Ordinal);
        foreach (DocumentAttachment attachment in document.Attachments)
        {
            bool allowed = options.Conformance switch
            {
                PdfAConformance.None or PdfAConformance.PdfA3b or PdfAConformance.PdfA3u or PdfAConformance.PdfA4f => true,
                _ => false,
            };
            if (!allowed)
            {
                (options.Layout?.OnWarning ?? document.DefaultLayoutOptions?.OnWarning)?.Invoke(new LayoutWarning(LayoutWarningKind.AttachmentNotEmbedded,
                    $"The attachment \"{attachment.Name}\" is not embedded: {options.Conformance} allows no such file; PDF/A-3 or PDF/A-4f does.", document, 0));
                continue;
            }

            // Names are keys in the embedded files tree: a second file of the same name gets a number.
            string name = attachment.Name.Length > 0 ? attachment.Name : "attachment";
            for (int n = 2; !names.Add(name); n++)
            {
                name = Path.GetFileNameWithoutExtension(attachment.Name) + $" ({n})" + Path.GetExtension(attachment.Name);
            }

            if (options.Conformance == PdfAConformance.None)
            {
                pdf.Attachments.Add(name, attachment.Data.Span, attachment.ContentType, attachment.Description, attachment.Modified);
            }
            else
            {
                pdf.Attachments.Add(name, attachment.Data.Span, PdfAttachmentRelationship.Data, attachment.ContentType ?? "application/octet-stream", attachment.Description, attachment.Modified);
            }
        }
    }
}
