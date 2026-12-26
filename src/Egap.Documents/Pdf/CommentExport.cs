using Egap.Documents.Layout;
using Egap.Pdf;

namespace Egap.Documents.Pdf;

/// <summary>How a document's comments go into the PDF.</summary>
public enum PdfCommentMode
{
    /// <summary>The default: comments are left out.</summary>
    None,

    /// <summary>
    /// Each comment becomes a PDF annotation any viewer shows and edits: a highlight over the text it is about (a note at its
    /// place when it is about no text) with its author, date and text in a popup, replies pointing at it.
    /// </summary>
    Annotations,

    /// <summary>
    /// Comments are printed in a pane on the right of each page, as Word prints markup: the page keeps its paper size, its
    /// content drawn at 76 %, each comment in a balloon beside its line with a line to it and its replies under it; balloons
    /// that do not fit go to a Comments list at the end, with their page numbers.
    /// </summary>
    Margin,
}

/// <summary>
/// Comments as markup annotations (ISO 32000-2, 12.5.6.2 to 12.5.6.10), as Acrobat writes them: a Highlight over the line
/// quads of the commented text, or a Text note where an empty range sits, with <c>/T</c>, <c>/M</c>, <c>/Contents</c> and
/// a popup; replies as Text annotations with <c>/IRT</c>; a resolved comment as a <c>Completed</c> review state reply.
/// Every annotation prints and has an appearance, as PDF/A asks; tagged output puts each in an <c>Annot</c> element of its
/// paragraph.
/// </summary>
internal sealed class CommentExport(DocumentLayout layout, Dictionary<PageLayout, PdfPage> pageOf, PdfTagger? tagger, bool includeResolved, Func<PageLayout, LayoutRect, LayoutRect>? map = null, CancellationToken cancellationToken = default)
{
    private static readonly PdfRgbColor Yellow = new(1, 0.92, 0.23);
    private readonly Dictionary<int, (PdfMarkupAnnotation Annotation, PdfPage Page)> annotations = [];
    private RangeIndex? index;

    public void Write()
    {
        List<Comment> comments = [.. layout.Document.Descendants<Comment>().Where(c => c.Ancestors().OfType<CommentStory>().FirstOrDefault() is null)];
        foreach (Comment comment in comments.Where(c => c.ParentId is null))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!includeResolved && comment.Done)
            {
                continue;
            }

            if (Place(comment) is { } placed)
            {
                Annotate(comment, placed.Page, placed.Rects);
            }
        }

        // Replies come after the comments they answer, in document order.
        Func<Comment, Comment?> thread = Threads(comments);
        foreach (Comment reply in comments.Where(c => c.ParentId is not null))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (thread(reply) is { } first && annotations.TryGetValue(first.Id, out (PdfMarkupAnnotation Annotation, PdfPage Page) parent))
            {
                // A reply answers the comment it names, which may itself be a reply in the thread.
                PdfMarkupAnnotation to = reply.ParentId is int id && annotations.TryGetValue(id, out (PdfMarkupAnnotation Annotation, PdfPage Page) direct) ? direct.Annotation : parent.Annotation;
                PdfTextAnnotation note = Reply(parent.Page, to, Contents(reply), reply.Author, reply.Date);
                annotations[reply.Id] = (note, parent.Page);
                Tag(first, parent.Page, note);
            }
        }
    }

    /// <summary>The page and the line rectangles of the text a comment is about, or of its mark when it is about none.</summary>
    internal (PageLayout Page, List<LayoutRect> Rects)? Place(Comment comment)
    {
        cancellationToken.ThrowIfCancellationRequested();
        index ??= new RangeIndex(layout);
        int start = index.Starts.GetValueOrDefault(comment.Id, -1);
        int end = index.Ends.GetValueOrDefault(comment.Id, -1);
        if (start >= 0 && end > start && index.TextBetween(start, end) is { } text)
        {
            return text;
        }

        // No text in the range: a note at the text just before the mark, or at the start of its paragraph.
        Inline anchor = start >= 0 ? index.Inlines[start] : comment;
        if (index.TextBefore(anchor) is { } before)
        {
            return (before.Page, [new LayoutRect(before.Bounds.Right, before.Bounds.Y, 0, before.Bounds.Height)]);
        }

        if (anchor.Ancestors().OfType<Paragraph>().FirstOrDefault() is { } paragraph
            && layout.FindBoxes(paragraph).FirstOrDefault(b => b.Box is LineBox) is { Page: not null } line)
        {
            LayoutRect first = line.Page.Shown((LineBox)line.Box, line.Box.Bounds);
            return (line.Page, [new LayoutRect(first.X, first.Y, 0, first.Height)]);
        }

        return null;
    }

    private void Annotate(Comment comment, PageLayout page, List<LayoutRect> rects)
    {
        // On a page scaled beside the margin pane, the marks follow the scaled text.
        if (map is not null)
        {
            rects = [.. rects.Select(r => map(page, r))];
        }

        if (!pageOf.TryGetValue(page, out PdfPage? pdfPage))
        {
            // On a page left out of the PDF.
            return;
        }

        double height = page.Height;
        PdfMarkupAnnotation annotation;
        if (rects.Exists(r => r.Width > 0))
        {
            List<PdfPoint> quads = [];
            foreach (LayoutRect r in rects.Where(r => r.Width > 0))
            {
                quads.AddRange(PdfTextMarkupAnnotation.Quad(new PdfRectangle(r.X, height - r.Bottom, r.Right, height - r.Y)));
            }

            annotation = new PdfHighlightAnnotation(quads);
        }
        else
        {
            // A note's icon sits above the line, at the place the comment marks.
            LayoutRect at = rects[0];
            annotation = new PdfTextAnnotation(new PdfRectangle(at.X, height - at.Y, at.X + 14, height - at.Y + 14)) { Icon = "Comment" };
        }

        annotation.Contents = Contents(comment);
        annotation.Author = comment.Author;
        annotation.ModificationDate = comment.Date;
        annotation.CreationDate = comment.Date;
        annotation.Color = Yellow;
        annotation.Flags = PdfAnnotationFlags.Print;
        pdfPage.Annotations.Add(annotation);
        PdfRectangle r0 = annotation.Rectangle;
        PdfPopupAnnotation popup = pdfPage.Annotations.AddPopup(annotation, new PdfRectangle(Math.Min(r0.Right + 4, page.Width - 4), r0.Top - 80, Math.Min(r0.Right + 184, page.Width), r0.Top));
        annotations[comment.Id] = (annotation, pdfPage);
        Tag(comment, pdfPage, annotation);

        // PDF/UA tags popups too, each with the text it shows (ISO 14289-1, 7.18.1).
        if (tagger is not null)
        {
            popup.Contents = annotation.Contents;
            Tag(comment, pdfPage, popup);
        }
        if (comment.Done)
        {
            PdfTextAnnotation state = Reply(pdfPage, annotation, "Completed", comment.Author, comment.Date);
            state.Dictionary["State"] = PdfString.FromText("Completed");
            state.Dictionary["StateModel"] = PdfString.FromText("Review");
            Tag(comment, pdfPage, state);
        }
    }

    /// <summary>A reply: a Text annotation pointing at <paramref name="parent"/>, of no area at its corner, as it shows in the thread rather than on the page.</summary>
    private static PdfTextAnnotation Reply(PdfPage page, PdfMarkupAnnotation parent, string contents, string author, DateTimeOffset? date)
    {
        PdfRectangle at = parent.Rectangle;
        PdfTextAnnotation reply = new(new PdfRectangle(at.Left, at.Top, at.Left, at.Top), contents)
        {
            Author = author,
            ModificationDate = date,
            CreationDate = date,
            Flags = PdfAnnotationFlags.Print,
        };
        page.Annotations.Add(reply);
        reply.InReplyTo = parent;
        return reply;
    }

    private void Tag(Comment comment, PdfPage page, PdfAnnotation annotation)
    {
        tagger?.TagAnnotation(comment, page, annotation);
    }

    /// <summary>
    /// Gives each reply among <paramref name="comments"/> the comment that starts its thread: null for a comment that answers
    /// none, and for one whose way up comes back to where it was. Each comment is walked past once.
    /// </summary>
    internal static Func<Comment, Comment?> Threads(IEnumerable<Comment> comments)
    {
        Dictionary<int, Comment> byId = [];
        foreach (Comment comment in comments)
        {
            byId.TryAdd(comment.Id, comment);
        }

        Dictionary<Comment, Comment?> tops = [];
        Comment? Answered(Comment comment) => comment.ParentId is int id ? byId.GetValueOrDefault(id) : null;

        Comment? Top(Comment from)
        {
            if (tops.TryGetValue(from, out Comment? known))
            {
                return known;
            }

            // Each comment on the way up is marked with none, so a way that comes back ends there.
            Comment last = from;
            Comment? top;
            while (true)
            {
                tops[last] = null;
                if (Answered(last) is not { } parent)
                {
                    top = last;
                    break;
                }

                if (tops.TryGetValue(parent, out top))
                {
                    break;
                }

                last = parent;
            }

            for (Comment at = from; top is not null; at = Answered(at)!)
            {
                tops[at] = top;
                if (at == last)
                {
                    break;
                }
            }

            return top;
        }

        return reply => Top(reply) is { } top && top != reply ? top : null;
    }

    internal static string Contents(Comment comment)
    {
        return string.Join("\n", comment.Story.Blocks.OfType<Paragraph>().Select(p => p.GetText().TrimEnd('\r', '\n')));
    }

    /// <summary>Rectangles on one line joined into one, as a highlight marks a line.</summary>
    private static List<LayoutRect> Lines(List<LayoutRect> rects)
    {
        List<LayoutRect> lines = [];
        foreach (LayoutRect r in rects.OrderBy(r => r.Y).ThenBy(r => r.X))
        {
            if (lines.Count > 0 && Math.Abs(lines[^1].Y - r.Y) < 0.5)
            {
                LayoutRect last = lines[^1];
                double x = Math.Min(last.X, r.X);
                double right = Math.Max(last.Right, r.Right);
                lines[^1] = new LayoutRect(x, last.Y, right - x, Math.Max(last.Height, r.Height));
            }
            else
            {
                lines.Add(r);
            }
        }

        return lines;
    }

    /// <summary>
    /// The document's inlines in order with its comment range marks by id, and the rectangles of each paragraph's runs found
    /// once, so that placing a comment costs no more than the number of runs in its range.
    /// </summary>
    private sealed class RangeIndex
    {
        private readonly DocumentLayout layout;
        private readonly List<int> runs = [];
        private readonly Dictionary<Paragraph, ParagraphRuns?> paragraphs = [];
        private readonly Dictionary<(int, int), (PageLayout Page, List<LayoutRect> Rects)?> ranges = [];
        private PageRect?[]? before;
        private Dictionary<Inline, int>? positions;

        public RangeIndex(DocumentLayout layout)
        {
            this.layout = layout;
            Inlines = [.. layout.Document.Descendants<Inline>()];
            for (int i = 0; i < Inlines.Count; i++)
            {
                Inline inline = Inlines[i];
                switch (inline)
                {
                    case CommentRangeStart mark:
                        Starts.TryAdd(mark.CommentId, i);
                        break;
                    case CommentRangeEnd mark:
                        Ends.TryAdd(mark.CommentId, i);
                        break;
                    case Run when Above<CommentStory>(inline) is null:
                        runs.Add(i);
                        break;
                }
            }
        }

        public List<Inline> Inlines { get; }

        public Dictionary<int, int> Starts { get; } = [];

        public Dictionary<int, int> Ends { get; } = [];

        /// <summary>The first page the text between two inlines is on and its lines there, or null when there is none.</summary>
        public (PageLayout Page, List<LayoutRect> Rects)? TextBetween(int start, int end)
        {
            if (ranges.TryGetValue((start, end), out (PageLayout Page, List<LayoutRect> Rects)? known))
            {
                return known;
            }

            // Runs that follow each other on a line are joined as they come.
            PageLayout? page = null;
            List<LayoutRect> lines = [];
            int from = runs.BinarySearch(start + 1);
            for (int i = from < 0 ? ~from : from; i < runs.Count && runs[i] < end; i++)
            {
                foreach (PageRect rect in Rects(Inlines[runs[i]]))
                {
                    LayoutRect r = rect.Bounds;
                    if (r.Width <= 0 || (page ??= rect.Page) != rect.Page)
                    {
                        continue;
                    }

                    if (lines.Count > 0 && lines[^1].Y == r.Y)
                    {
                        LayoutRect line = lines[^1];
                        double x = Math.Min(line.X, r.X);
                        lines[^1] = new LayoutRect(x, r.Y, Math.Max(line.Right, r.Right) - x, Math.Max(line.Height, r.Height));
                    }
                    else
                    {
                        lines.Add(r);
                    }
                }
            }

            (PageLayout Page, List<LayoutRect> Rects)? found = page is null ? null : (page, Lines(lines));
            ranges[(start, end)] = found;
            return found;
        }

        /// <summary>The last rectangle of the run nearest before <paramref name="anchor"/>, not leaving its paragraph.</summary>
        public PageRect? TextBefore(Inline anchor)
        {
            if (positions is null)
            {
                positions = new(Inlines.Count);
                for (int i = 0; i < Inlines.Count; i++)
                {
                    positions[Inlines[i]] = i;
                }
            }

            if (!positions.TryGetValue(anchor, out int at))
            {
                return null;
            }

            if (before is null)
            {
                before = new PageRect?[Inlines.Count];
                Paragraph? paragraph = null;
                PageRect? last = null;
                for (int i = 0; i < Inlines.Count; i++)
                {
                    Paragraph? own = Above<Paragraph>(Inlines[i]);
                    if (own != paragraph)
                    {
                        paragraph = own;
                        last = null;
                    }

                    before[i] = last;
                    if (Inlines[i] is Run)
                    {
                        foreach (PageRect rect in Rects(Inlines[i]))
                        {
                            if (rect.Bounds.Width > 0)
                            {
                                last = rect;
                            }
                        }
                    }
                }
            }

            return before[at];
        }

        private IEnumerable<PageRect> Rects(Inline run)
        {
            if (Above<Paragraph>(run) is not { } paragraph)
            {
                return [];
            }

            // One run of a paragraph is asked of the layout; from the second on, the paragraph's runs are found once.
            if (!paragraphs.TryGetValue(paragraph, out ParagraphRuns? found))
            {
                paragraphs[paragraph] = null;
                return layout.GetTextRects(run);
            }

            if (found is null)
            {
                paragraphs[paragraph] = found = new ParagraphRuns(layout, paragraph);
            }

            return found.Rects(run);
        }

        private static T? Above<T>(Node node)
            where T : Node
        {
            for (Node? at = node.Parent; at is not null; at = at.Parent)
            {
                if (at is T found)
                {
                    return found;
                }
            }

            return null;
        }
    }
}
