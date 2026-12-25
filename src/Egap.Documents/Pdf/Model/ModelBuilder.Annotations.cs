using System.Globalization;

using Egami;
using Egami.Pixels;

using Egap.Pdf;


using Picture = Egap.Documents.Picture;

namespace Egap.Documents.Pdf;

/// <summary>A page that is only a picture of a page: no text, one image over most of it.</summary>
internal sealed record ScannedPage(PageImage Image);

internal sealed partial class ModelBuilder
{
    /// <summary>Markup annotations that become comments when they carry text.</summary>
    private static readonly HashSet<string> NoteKinds = ["Text", "Highlight", "Underline", "StrikeOut", "Squiggly", "Caret", "Square", "Circle", "Polygon", "PolyLine", "Ink", "Stamp"];

    /// <summary>
    /// A paragraph written from a page, where it was on it, and whether text added for an annotation goes into it (a table
    /// cell, or a paragraph added for a page with none) rather than into a frame anchored to it.
    /// </summary>
    private readonly record struct Written(int Page, PageBox Box, Paragraph Paragraph, bool Inline = false);

    /// <summary>How many paragraphs the annotations of one page are matched against in all, before the rest take the first.</summary>
    private const int NearestWork = 20_000_000;

    private readonly List<Written> written = [];
    private int currentPage;
    private readonly List<(Hyperlink Link, int Page, double? Top)> internalLinks = [];

    /// <summary>
    /// A scanned page (design Q9) kept as a picture across the text area with a warning, since Egap does no OCR of its own;
    /// <see cref="PdfToDocument.ConvertAsync"/> with an OCR engine gives such pages their text before they get here.
    /// </summary>
    private void WriteScan(BlockContainer body, ScannedPage scan, PlacedItem placed)
    {
        int index = placed.Page.Content.Index;
        options.OnWarning?.Invoke(new PdfToDocumentWarning(PdfToDocumentWarningKind.ScannedPage, index,
            $"Page {index + 1} is a scanned picture with no text; it is kept as a picture."));

        PageBox box = scan.Image.Shown.Intersect(placed.Page.Content.Bounds);
        ImageData image = ScenePictures.Scan(pdf, placed.Page, scan.Image, options.FigureResolution);
        double scale = Math.Min(1, placed.Frame.Width / Math.Max(box.Width, 1));
        Paragraph paragraph = new(document) { Style = styles.Normal.Style };
        paragraph.Format.SpaceBefore = 0;
        paragraph.Format.SpaceAfter = 0;
        paragraph.Format.FirstLineIndent = 0;
        paragraph.Format.LeftIndent = 0;
        paragraph.Format.Alignment = ParagraphAlignment.Center;
        paragraph.Inlines.Add(new Picture(document, image, Math.Round(box.Width * scale, 2), Math.Round(box.Height * scale, 2)));
        body.Blocks.Add(paragraph);
        TakeFloats(paragraph);
        written.Add(new(index, box, paragraph));
        last = null;
        lastTable = null;
    }

    /// <summary>The words a highlight or other text markup covers: the glyphs whose centres lie in its quadrilaterals, in reading order.</summary>
    private static string Marked(PageContent content, PageAnnotation note)
    {
        if (note.Quads.Count == 0)
        {
            return "";
        }

        System.Text.StringBuilder text = new();
        foreach (PageGlyph glyph in content.Glyphs)
        {
            if (!glyph.IsArtifact && note.Quads.Any(q => q.Contains(glyph.Box.CenterX, glyph.Box.CenterY)))
            {
                text.Append(glyph.IsSpace ? " " : glyph.Text);
            }
        }

        return string.Join(' ', text.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// Puts the comment's range around <paramref name="marked"/> where it is in the paragraph's runs (spacing aside), splitting
    /// runs at its ends; false when the words are not found there.
    /// </summary>
    private bool MarkRange(Paragraph paragraph, Comment comment, string marked)
    {
        if (marked.Length == 0)
        {
            return false;
        }

        // The paragraph's text with runs of white space as one space, each character mapped to its run and offset.
        List<Run> runs = [.. paragraph.Inlines.OfType<Run>()];
        System.Text.StringBuilder flat = new();
        List<(int Run, int Offset)> map = [];
        for (int r = 0; r < runs.Count; r++)
        {
            string text = runs[r].Text;
            for (int i = 0; i < text.Length; i++)
            {
                bool space = char.IsWhiteSpace(text[i]);
                if (space && (flat.Length == 0 || flat[^1] == ' '))
                {
                    continue;
                }

                flat.Append(space ? ' ' : text[i]);
                map.Add((r, i));
            }
        }

        int at = flat.ToString().IndexOf(marked, StringComparison.Ordinal);
        if (at < 0)
        {
            return false;
        }

        (int firstRun, int firstOffset) = map[at];
        (int lastRun, int lastOffset) = map[at + marked.Length - 1];
        Run first = runs[firstRun];
        Run last = runs[lastRun];

        // The end first, so the start's offsets still hold when the same run holds both.
        Run endRun = Split(last, lastOffset + 1).Head;
        Run startRun = Split(firstRun == lastRun ? endRun : first, firstOffset).Tail;
        if (firstRun == lastRun)
        {
            endRun = startRun;
        }

        int startIndex = paragraph.Inlines.IndexOf(startRun);
        paragraph.Inlines.Insert(startIndex, new CommentRangeStart(document, comment));
        int endIndex = paragraph.Inlines.IndexOf(endRun);
        paragraph.Inlines.Insert(endIndex + 1, new CommentRangeEnd(document, comment));
        paragraph.Inlines.Insert(endIndex + 2, comment);
        return true;

        (Run Head, Run Tail) Split(Run run, int offset)
        {
            if (offset <= 0)
            {
                return (run, run);
            }

            if (offset >= run.Text.Length)
            {
                return (run, run);
            }

            Run tail = run.Clone();
            tail.Text = run.Text[offset..];
            run.Text = run.Text[..offset];
            paragraph.Inlines.Insert(paragraph.Inlines.IndexOf(run) + 1, tail);
            return (run, tail);
        }
    }

    /// <summary>
    /// What annotations carry (design Q9), once the body is written: links inside the document point at a bookmark on the
    /// paragraph at their target; notes and markup with text become comments on the paragraph they sit on (replies as
    /// replies); filled form fields and text typed on the page show their text where they are. A page that has any of these
    /// and no paragraph gets one.
    /// </summary>
    private void Annotations()
    {
        if (internalLinks.Count == 0 && !annotated)
        {
            return;
        }

        AnchorEmptyPages();
        ILookup<int, Written> byPage = written.Where(w => w.Paragraph.Parent is not null).ToLookup(w => w.Page);
        ResolveLinks(byPage);
        Dictionary<PdfDictionary, Comment> comments = new(ReferenceEqualityComparer.Instance);
        HashSet<Paragraph> filled = new(ReferenceEqualityComparer.Instance);
        foreach (PageDraft page in pages)
        {
            int index = page.Content.Index;
            List<Written> onPage = [.. byPage[index]];
            if (onPage.Count == 0)
            {
                continue;
            }

            int work = NearestWork;
            Written Near(List<Written> among, PageBox box)
            {
                if (work < among.Count)
                {
                    return among[0];
                }

                work -= among.Count;
                return Nearest(among, box);
            }

            // Notes first, replies after the note they answer; a review state reply marks its note resolved.
            foreach (PageAnnotation note in page.Content.Annotations.Where(IsNote)
                .OrderBy(a => a.Annotation.Dictionary.Get("IRT") is null ? 0 : 1))
            {
                Comment comment;
                string author = Clean(note.Author ?? "");
                PdfDictionary? parent = note.Annotation.Dictionary.Get<PdfDictionary>("IRT");
                if (note.Annotation.Dictionary.GetText("State") is { } state)
                {
                    if (parent is not null && comments.TryGetValue(parent, out Comment? stated) && note.Annotation.Dictionary.GetText("StateModel") is null or "Review")
                    {
                        stated.Done = state == "Completed";
                    }

                    continue;
                }

                string[] lines = TextLines(note.Contents!);
                if (parent is not null && comments.TryGetValue(parent, out Comment? to))
                {
                    comment = to.AddReply(author, "", note.Annotation.ModificationDate);
                    AddLine(comment.Story.Blocks.OfType<Paragraph>().Last(), lines[0]);
                    foreach (string line in lines.Skip(1))
                    {
                        AddLine(comment.AddParagraph(), line);
                    }
                }
                else
                {
                    comment = new Comment(document, author, note.Annotation.ModificationDate);
                    foreach (string line in lines)
                    {
                        AddLine(comment.AddParagraph(), line);
                    }

                    Paragraph target = Near(onPage, note.Box).Paragraph;
                    if (!MarkRange(target, comment, Marked(page.Content, note)))
                    {
                        target.Inlines.Insert(0, new CommentRangeStart(document, comment));
                        target.Inlines.Add(new CommentRangeEnd(document, comment));
                        target.Inlines.Add(comment);
                    }
                }

                comments[note.Annotation.Dictionary] = comment;
            }

            List<Written> anchors = [.. onPage.Where(w => !w.Inline)];
            foreach (PageAnnotation shown in page.Content.Annotations)
            {
                if (ShownText(shown) is not { Length: > 0 } value || !Placeable(shown.Box))
                {
                    continue;
                }

                Shape? frame = null;
                Paragraph text;
                if (anchors.Count > 0)
                {
                    frame = Frame(shown.Box, WrapMode.InFrontOfText);
                    text = Framed(styles.Normal);
                    frame.TextBox!.Blocks.Add(text);
                }
                else
                {
                    // A frame placed on the page cannot be anchored in a table cell, so the text goes into the paragraph.
                    Written holder = onPage.FirstOrDefault(w => w.Box.Contains(shown.Box.CenterX, shown.Box.CenterY));
                    text = holder.Paragraph ?? Near(onPage, shown.Box).Paragraph;
                    if (!filled.Add(text) || text.Inlines.Any(i => i is Run or Tab))
                    {
                        text.AddBreak();
                    }
                }

                string[] lines = TextLines(value);
                for (int i = 0; i < lines.Length; i++)
                {
                    if (i > 0)
                    {
                        text.AddBreak();
                    }

                    AddLine(text, lines[i]);
                }

                if (frame is not null)
                {
                    Near(anchors, shown.Box).Paragraph.Inlines.Insert(0, frame);
                }
            }
        }
    }

    /// <summary>Whether an annotation may put a comment or text into the document.</summary>
    private static bool Carries(PageAnnotation annotation)
    {
        return annotation.Subtype is "Widget" or "FreeText" || IsNote(annotation);
    }

    private static bool IsNote(PageAnnotation annotation)
    {
        return NoteKinds.Contains(annotation.Subtype) && annotation.Contents is { Length: > 0 };
    }

    /// <summary>The text an annotation shows on the page: a filled field's value, or the text typed with a free text annotation.</summary>
    private static string? ShownText(PageAnnotation annotation)
    {
        return annotation.Subtype switch
        {
            "Widget" => FieldText(annotation),
            "FreeText" => annotation.Contents,
            _ => null,
        };
    }

    /// <summary>
    /// Adds a paragraph for each page that wrote none and has comments, shown text or a link to it, before the next page's
    /// content.
    /// </summary>
    private void AnchorEmptyPages()
    {
        HashSet<int> have = [.. written.Where(w => w.Paragraph.Parent is not null).Select(w => w.Page)];
        HashSet<int> linkedTo = [.. internalLinks.Select(l => l.Page)];
        foreach (PageDraft page in pages)
        {
            int index = page.Content.Index;
            if (have.Contains(index) || (!linkedTo.Contains(index) && !page.Content.Annotations.Any(a => IsNote(a) || ShownText(a) is { Length: > 0 })))
            {
                continue;
            }

            Paragraph anchor = new(document) { Style = styles.Normal.Style };
            Node? next = written.FirstOrDefault(w => w.Page > index && w.Paragraph.Parent is not null).Paragraph;
            while (next is not null && next.Parent is not Documents.Body)
            {
                next = next.Parent;
            }

            if (next is Block block && next.Parent is Documents.Body body)
            {
                body.Blocks.Insert(body.Blocks.IndexOf(block), anchor);
            }
            else if (document.Sections.Count > 0)
            {
                document.Sections[^1].Body.Blocks.Add(anchor);
            }
            else
            {
                continue;
            }

            written.Add(new(index, page.Content.Bounds, anchor, Inline: true));
        }
    }

    /// <summary>The paragraph an annotation belongs to: one it overlaps, else the last above it, else the first on the page.</summary>
    private static Written Nearest(List<Written> onPage, PageBox box)
    {
        foreach (Written w in onPage)
        {
            if (!w.Box.Intersect(box).IsEmpty)
            {
                return w;
            }
        }

        int above = onPage.FindLastIndex(w => w.Box.Top <= box.Top);
        return onPage[Math.Max(above, 0)];
    }

    /// <summary>A form field's value as text: the text, the choice, a ticked or empty box for a check box or radio button.</summary>
    private static string? FieldText(PageAnnotation widget)
    {
        if (widget.Annotation is not PdfWidgetAnnotation annotation || annotation.Field is not PdfField field)
        {
            return null;
        }

        return field switch
        {
            PdfTextField text => text.IsPassword ? null : text.Value,
            PdfCheckBoxField box => box.IsChecked ? "\u2612" : "\u2610",
            PdfRadioButtonField radio => annotation.AppearanceState is string state && state != "Off" && state == radio.Value ? "\u25C9" : "\u25CB",
            PdfComboBoxField combo => combo.Value,
            PdfListBoxField list => list.Values.Count > 0 ? string.Join(", ", list.Values) : null,
            _ => null,
        };
    }

    /// <summary>Gives each link inside the document a bookmark to go to: on the first paragraph at or below its target on the target page.</summary>
    private void ResolveLinks(ILookup<int, Written> byPage)
    {
        Dictionary<Paragraph, string> marks = new(ReferenceEqualityComparer.Instance);
        foreach ((Hyperlink link, int page, double? top) in internalLinks)
        {
            if (!byPage.Contains(page))
            {
                continue;
            }

            Paragraph target = (top is double y ? byPage[page].FirstOrDefault(c => c.Box.Bottom >= y - 2).Paragraph : null) ?? byPage[page].First().Paragraph;
            if (!marks.TryGetValue(target, out string? name))
            {
                name = "_Page" + (page + 1).ToString(CultureInfo.InvariantCulture) + "_" + marks.Count.ToString(CultureInfo.InvariantCulture);
                marks[target] = name;
                target.Inlines.Insert(0, new BookmarkEnd(document, name));
                target.Inlines.Insert(0, new BookmarkStart(document, name));
            }

            link.Anchor = name;
        }
    }
}
