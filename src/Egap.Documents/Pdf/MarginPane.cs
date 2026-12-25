using System.Globalization;
using System.Numerics;

using Egami.Drawing;
using Egami.Pixels;

using Egap.Documents.Layout;
using Egap.Pdf;

namespace Egap.Documents.Pdf;

/// <summary>
/// The pane Word prints beside a page with markup: comment balloons (<see cref="PdfCommentMode.Margin"/>) and the balloons of
/// tracked changes (<see cref="LayoutOptions.RevisionBalloons"/>) in one stack, in the order of their anchors. A page with
/// balloons keeps its paper size: its content shrinks to the left, by Word's rule s = W / (W − right margin + 266.45), and
/// is centred top to bottom; a grey pane fills the rest. A page without balloons prints at full size. Balloons that do not
/// fit on their page go to a list at the end of the document, each with its page number.
/// </summary>
/// <remarks>The sizes are Word 16's, measured from its PDF export with markup, in the page's own (unscaled) points.</remarks>
internal sealed class MarginPane
{
    /// <summary>The width Word's pane takes beside the text: its Preferred width option, 9.4 cm.</summary>
    public const double PaneWidth = 266.45;

    private const double PaneLead = 7.1;
    private const double BalloonInset = 23.76;
    private const double BalloonWidth = 232.9;
    private const double Corner = 3;
    private const double Border = 0.48;
    private const double PadX = 4.55;
    private const double PadY = 2.1;
    private const double Gap = 1.2;
    private const double FontSize = 9;
    private const double LineBelow = 3;
    private const double BendPast = 4.4;
    private const double ArrowAbove = 3.73;
    private const double Landing = 6;
    private const float Dot = 0.186f;
    private const string LabelFont = "Segoe UI";

    private static readonly Rgba8 PaneFill = new(0xF2, 0xF2, 0xF2, 255);
    private static readonly Rgba8 White = new(255, 255, 255, 255);

    /// <summary>The light fills of comment balloons and commented text, by author colour; Word's for its first two colours.</summary>
    private static readonly Dictionary<Rgba8, Rgba8> LightFills = new()
    {
        [new(0xD1, 0x34, 0x38, 255)] = new(0xF8, 0xDC, 0xDD, 255),
        [new(0x00, 0x78, 0xD4, 255)] = new(0xD5, 0xED, 0xFF, 255),
    };

    private readonly DocumentLayout layout;

    /// <summary>Whether pages are drawn on the document's page colour (<see cref="PdfExportOptions.DrawPageColor"/>).</summary>
    public bool DrawPageColor { get; init; } = true;

    private readonly LayoutOptions? layoutOptions;
    private readonly PdfTagger? tagger;
    private readonly FormatDescriptionOptions describe;
    private readonly Dictionary<string, double> lineHeights = new(StringComparer.Ordinal);
    private readonly Dictionary<PageLayout, List<Item>> items = [];
    private readonly Dictionary<PageLayout, double> scales = [];
    private readonly Dictionary<Comment, string> labels = [];
    private readonly Dictionary<string, (int Number, bool DestinationFirst)> moves = new(StringComparer.Ordinal);
    private readonly List<(string Page, Item Item)> overflow = [];
    private Dictionary<string, int>? authors;

    public MarginPane(DocumentLayout layout, LayoutOptions? layoutOptions, PdfTagger? tagger, bool comments, bool includeResolved, FormatDescriptionOptions? describe = null, CancellationToken cancellationToken = default)
    {
        this.layout = layout;
        this.layoutOptions = layoutOptions;
        this.tagger = tagger;
        this.describe = describe ?? new FormatDescriptionOptions();
        if (comments)
        {
            AddComments(includeResolved, cancellationToken);
        }

        if (layout.Pages.Any(p => p.Balloons != RevisionBalloons.Inline))
        {
            NumberMoves();
            foreach (PageLayout page in layout.Pages)
            {
                AddRevisions(page);
            }
        }

        foreach (PageLayout page in items.Keys.ToList())
        {
            // In the order of their anchors: by line, then across it; anchors at one place keep the text's order.
            items[page] = [.. items[page].OrderBy(i => Math.Round(i.Y, 1)).ThenBy(i => i.X)];
            scales[page] = ScaleFor(page);
        }
    }

    /// <summary>The scale a page's content is drawn at: Word's for a page with balloons, 1 for any other.</summary>
    public double ScaleOf(PageLayout page)
    {
        return scales.TryGetValue(page, out double scale) ? scale : 1;
    }

    /// <summary>Where a point on the laid-out page lands on the printed page.</summary>
    public Vector2 Map(PageLayout page, double x, double y)
    {
        double s = ScaleOf(page);
        return new Vector2((float)(x * s), (float)((page.Height * (1 - s) / 2) + (y * s)));
    }

    /// <summary>A rectangle on the laid-out page as it lands on the printed page.</summary>
    public LayoutRect Map(PageLayout page, LayoutRect r)
    {
        double s = ScaleOf(page);
        Vector2 at = Map(page, r.X, r.Y);
        return new LayoutRect(at.X, at.Y, r.Width * s, r.Height * s);
    }

    /// <summary>Word's scale for a page with balloons: the text and the pane beside it fill the paper's width.</summary>
    internal static double ScaleFor(PageLayout page)
    {
        return Math.Min(1, page.Width / (TextRight(page) + PaneWidth));
    }

    /// <summary>The right edge of the page's text, as Word takes it: the page less its right margin, whatever the columns.</summary>
    private static double TextRight(PageLayout page)
    {
        return page.Width - (page.Section.PageSetup.MarginRight ?? 72);
    }

    /// <summary>
    /// Draws a page: with balloons, the pane, the page's content scaled to the left of it with the commented text shaded,
    /// then each balloon as near its anchor's line as the others let it, with a dotted line from its anchor along under the
    /// text to past the text's right edge and then straight to the balloon's first line. Without balloons, the page as it is.
    /// </summary>
    public void DrawPage(PageLayout page, PdfCanvas canvas, LayoutDrawObserver? observer)
    {
        bool pageColor = DrawPageColor && page.DrawPageColor;
        if (!items.TryGetValue(page, out List<Item>? list))
        {
            page.Draw(canvas, observer, pageColor);
            return;
        }

        // The page colour fills the whole sheet, pane included, under everything; the scaled page then draws without it.
        if (pageColor)
        {
            PageDrawing.DrawPageColor(page.Section.Document, canvas, observer, new RectF(0, 0, (float)page.Width, (float)page.Height));
        }

        double s = ScaleOf(page);
        double textRight = TextRight(page);
        double paneX = textRight + PaneLead;
        double balloonX = paneX + BalloonInset;
        canvas.Save();
        canvas.Translate(0, (float)(page.Height * (1 - s) / 2));
        canvas.Scale((float)s);
        Decoration(canvas, () => canvas.FillRect(new RectF((float)paneX, 0, (float)((page.Width / s) - paneX), (float)page.Height), PaneFill));
        foreach (CommentItem thread in list.OfType<CommentItem>())
        {
            Decoration(canvas, () => Shade(canvas, thread));
        }

        page.Draw(canvas, observer, pageColor: false);

        // Each item's balloons laid out at the balloon's text width, kept together.
        List<(Item Item, List<Box> Boxes, double Height)> groups = [];
        foreach (Item item in list)
        {
            List<Box> boxes = [.. item.Balloons(this).Select(b => b with { Text = Lay(b.Content, b.Comment is null) })];
            groups.Add((item, boxes, boxes.Sum(b => b.Height) + (Gap * (boxes.Count - 1))));
        }

        // When the balloons do not all fit in the pane, Word keeps the first balloon beside each line and drops the others
        // (fixture 23: twelve lines of six deletions print twelve balloons); here they go to the list at the end. If even
        // those do not fit, as many as fit stay, in their order.
        List<Item> dropped = [];
        if (Height(groups) > page.Height)
        {
            HashSet<double> lines = [];
            foreach (var group in groups.ToList())
            {
                if (!lines.Add(Math.Round(group.Item.Y, 1)))
                {
                    dropped.Add(group.Item);
                    groups.Remove(group);
                }
            }
        }

        int kept = 0;
        double used = 0;
        while (kept < groups.Count && used + groups[kept].Height + (kept > 0 ? Gap : 0) <= page.Height)
        {
            used += groups[kept].Height + (kept > 0 ? Gap : 0);
            kept++;
        }

        dropped.AddRange(groups.Skip(kept).Select(g => g.Item));
        overflow.AddRange(dropped.OrderBy(list.IndexOf).Select(item => (page.Number, item)));

        // A balloon wants its top level with the top of its anchor's line, as Word places them.
        double[] tops = Stack([.. groups.Take(kept).Select(g => (g.Height, g.Item.Top))], 0, page.Height, Gap);
        Stroke dotted = new(Dot) { Dash = new DashPattern([Dot, Dot], 0) };
        float bend = (float)(textRight + BendPast);
        for (int i = 0; i < kept; i++)
        {
            (Item item, List<Box> boxes, _) = groups[i];
            Vector2 anchor = new((float)item.X, (float)item.Y);
            double top = tops[i];
            Decoration(canvas, () =>
            {
                // Along under the line to past the text, then on to each balloon of the item: a comment's replies get a
                // line of their own from the same point, as Word draws them.
                Vector2 from = anchor;
                if (item is RevisionItem { IsParagraphFormat: true })
                {
                    // A paragraph's formatting change has no mark in the text: an arrow at the text's right edge, level with
                    // the middle of the paragraph's first line, points back at it.
                    from = new Vector2(bend, anchor.Y);
                    float tip = (float)(textRight + 0.07);
                    canvas.FillPath(Egami.Drawing.Path.Polygon([new Vector2(tip, anchor.Y), new Vector2(tip + 3f, anchor.Y - 1.43f), new Vector2(tip + 3f, anchor.Y + 1.43f)], close: true), item.Color);
                    canvas.DrawLine(new Vector2(tip + 3f, anchor.Y), from, dotted, item.Color);
                }
                else if (anchor.X < bend)
                {
                    from = new Vector2(bend, anchor.Y);
                    canvas.DrawLine(anchor, from, dotted, item.Color);
                }

                double at = top;
                foreach (Box box in boxes)
                {
                    canvas.DrawLine(from, new Vector2((float)balloonX, (float)(at + Landing)), dotted, item.Color);
                    at += box.Height + Gap;
                }
            });

            double at = tops[i];
            foreach (Box box in boxes)
            {
                RectF rect = new((float)balloonX, (float)at, (float)BalloonWidth, (float)box.Height);
                if (tagger is not null)
                {
                    if (box.Comment is { } comment)
                    {
                        canvas.BeginTag(tagger.BalloonElement(comment));
                    }
                    else
                    {
                        canvas.BeginArtifact();
                    }
                }

                Egami.Drawing.Path shape = Egami.Drawing.Path.RoundRect(new RoundRect(rect, (float)Corner));
                canvas.FillPath(shape, box.Fill);
                canvas.StrokePath(shape, new Stroke((float)Border), box.Edge);
                canvas.Save();
                canvas.Translate((float)(balloonX + PadX), (float)(at + PadY));
                box.Text!.Draw(canvas);
                canvas.Restore();
                if (box.More)
                {
                    More(canvas, rect, box.Edge);
                }

                if (tagger is not null)
                {
                    canvas.EndTag();
                }

                at += box.Height + Gap;
            }
        }

        canvas.Restore();
    }

    /// <summary>The small button with three dots at a balloon's bottom right that says the balloon shows only part of the change.</summary>
    private static void More(PdfCanvas canvas, RectF balloon, Rgba8 edge)
    {
        RectF button = new(balloon.Right - 12, balloon.Bottom - 7.5f, 10, 6);
        Egami.Drawing.Path shape = Egami.Drawing.Path.RoundRect(new RoundRect(button, 1.5f));
        canvas.FillPath(shape, White);
        canvas.StrokePath(shape, new Stroke((float)Border), edge);
        for (int i = 0; i < 3; i++)
        {
            canvas.FillRect(new RectF(button.Left + 2.6f + (i * 2), button.Bottom - 2f, 0.8f, 0.8f), new Rgba8(0, 0, 0, 255));
        }
    }

    /// <summary>A comment's range shaded in its author's light colour, with a thin bracket at each end, as Word marks it.</summary>
    private static void Shade(PdfCanvas canvas, CommentItem thread)
    {
        Stroke thin = new(Dot);
        foreach (LayoutRect line in thread.Lines.Where(l => l.Width > 0))
        {
            canvas.FillRect(new RectF((float)line.X, (float)line.Y, (float)line.Width, (float)line.Height), thread.Light);
        }

        LayoutRect first = thread.Lines[0];
        LayoutRect last = thread.Lines[^1];
        canvas.DrawLine(new Vector2((float)first.X, (float)first.Y), new Vector2((float)first.X, (float)first.Bottom), thin, thread.Color);
        canvas.DrawLine(new Vector2((float)last.Right, (float)last.Y), new Vector2((float)last.Right, (float)last.Bottom), thin, thread.Color);
    }

    /// <summary>The height of balloon groups stacked with Word's gap between them.</summary>
    private static double Height(List<(Item Item, List<Box> Boxes, double Height)> groups)
    {
        return groups.Sum(g => g.Height) + (Gap * Math.Max(0, groups.Count - 1));
    }

    /// <summary>
    /// The tops of boxes of the given heights, each as near its wanted top as it can be without overlapping the others,
    /// within <paramref name="top"/> and <paramref name="bottom"/>: pushed down below the box above, then pulled up where
    /// the boxes would run past the bottom. The boxes are known to fit together.
    /// </summary>
    internal static double[] Stack(IReadOnlyList<(double Height, double Want)> boxes, double top, double bottom, double gap)
    {
        double[] tops = new double[boxes.Count];
        double next = top;
        for (int i = 0; i < boxes.Count; i++)
        {
            tops[i] = Math.Max(boxes[i].Want, next);
            next = tops[i] + boxes[i].Height + gap;
        }

        double limit = bottom;
        for (int i = boxes.Count - 1; i >= 0; i--)
        {
            tops[i] = Math.Max(top, Math.Min(tops[i], limit - boxes[i].Height));
            limit = tops[i] - gap;
        }

        return tops;
    }

    /// <summary>Draws what is only a mark (the pane, shading, lines) as an artifact in tagged output.</summary>
    private void Decoration(PdfCanvas canvas, Action draw)
    {
        if (tagger is not null)
        {
            canvas.BeginArtifact();
        }

        draw();
        if (tagger is not null)
        {
            canvas.EndTag();
        }
    }

    /// <summary>Adds pages listing the balloons that did not fit beside their page, after the document's last page.</summary>
    public void AddOverflow(PdfDocument pdf)
    {
        if (overflow.Count == 0)
        {
            return;
        }

        bool hasComments = overflow.Exists(o => o.Item is CommentItem);
        bool hasChanges = overflow.Exists(o => o.Item is not CommentItem);
        PageLayout lastPage = layout.Pages[^1];
        Document list = new();
        Section section = list.AddSection();
        section.PageSetup.PageWidth = lastPage.Width;
        section.PageSetup.PageHeight = lastPage.Height;
        section.PageSetup.MarginTop = section.PageSetup.MarginBottom = section.PageSetup.MarginLeft = section.PageSetup.MarginRight = 72;
        Paragraph heading = section.Body.AddParagraph(hasComments && hasChanges ? "Comments and Changes" : hasComments ? "Comments" : "Changes");
        heading.Format.OutlineLevel = 0;
        heading.Format.SpaceAfter = 12;
        heading.Runs.Single().Format.Bold = true;
        heading.Runs.Single().Format.Size = 14;
        foreach ((string page, Item item) in overflow)
        {
            bool first = true;
            foreach (Box box in item.Balloons(this))
            {
                Paragraph entry = section.Body.AddParagraph();
                entry.Format.SpaceBefore = first ? 6 : 2;
                entry.Format.SpaceAfter = 0;
                if (first)
                {
                    Run where = entry.AddRun("Page " + page + "  ");
                    where.Format.Bold = true;
                    where.Format.Size = FontSize;
                }
                else
                {
                    entry.Format.LeftIndent = 12;
                }

                box.Content(entry);
                first = false;
            }
        }

        foreach (PageLayout page in list.Layout(layoutOptions).Pages)
        {
            PdfPage pdfPage = pdf.Pages.AddBlank(new PdfRectangle(0, 0, page.Width, page.Height));
            using PdfCanvas canvas = new(pdfPage);
            if (tagger is not null)
            {
                canvas.BeginTag(tagger.CommentsElement());
            }

            page.Draw(canvas);
            if (tagger is not null)
            {
                canvas.EndTag();
            }
        }
    }

    /// <summary>
    /// A balloon's text laid out at the balloon's inner width. In a change's balloon Word spaces the lines by the changed
    /// text's font alone, the bold Segoe UI label not making the first line taller: "Deleted:" before Calibri text is a
    /// Calibri line high.
    /// </summary>
    private PageLayout Lay(Action<Paragraph> content, bool change = false)
    {
        PageLayout laid = Lay(content, null);
        if (change && laid.Boxes.SelectMany(b => b.Descendants()).OfType<LineBox>().FirstOrDefault() is { } first)
        {
            Paragraph source = first.Content.Source;
            Run? last = source.Runs.LastOrDefault();
            if (source.Runs.Count() > 1 && last is not null && last.Format.FontAscii is not LabelFont)
            {
                string? font = last.Format.FontAscii;
                if (!lineHeights.TryGetValue(font ?? "", out double height))
                {
                    PageLayout plain = Lay(p => Text(p, "x", font), null);
                    height = plain.Boxes.SelectMany(b => b.Descendants()).OfType<LineBox>().First().Bounds.Height;
                    lineHeights[font ?? ""] = height;
                }

                return Lay(content, height);
            }
        }

        return laid;
    }

    private PageLayout Lay(Action<Paragraph> content, double? exactly)
    {
        Document text = new();
        Section section = text.AddSection();
        section.PageSetup.PageWidth = BalloonWidth - (2 * PadX);
        section.PageSetup.PageHeight = 4000;
        section.PageSetup.MarginTop = section.PageSetup.MarginBottom = section.PageSetup.MarginLeft = section.PageSetup.MarginRight = 0;
        Paragraph paragraph = section.Body.AddParagraph();
        paragraph.Format.SpaceAfter = 0;
        paragraph.Format.SpaceBefore = 0;
        paragraph.Format.LineSpacing = exactly ?? 1;
        paragraph.Format.LineSpacingRule = exactly is null ? LineSpacingRule.Multiple : LineSpacingRule.Exactly;
        content(paragraph);
        return text.Layout(layoutOptions).Pages[0];
    }

    /// <summary>The height a balloon's laid-out text takes, with the balloon's padding.</summary>
    private static double HeightOf(PageLayout text)
    {
        double height = text.Boxes.Count == 0 ? 0 : text.Boxes.Max(b => b.Bounds.Bottom) - text.Boxes.Min(b => b.Bounds.Y);
        return Math.Max(height, FontSize * 1.2) + (2 * PadY);
    }

    /// <summary>A label in Word's balloon type: Segoe UI Bold, 9 points.</summary>
    private static void Label(Paragraph paragraph, string label)
    {
        Run run = paragraph.AddRun(label);
        run.Format.FontAscii = run.Format.FontHighAnsi = run.Format.FontComplexScript = LabelFont;
        run.Format.Bold = true;
        run.Format.Size = FontSize;
    }

    /// <summary>A balloon's text at 9 points in the given font.</summary>
    private static void Text(Paragraph paragraph, string text, string? font)
    {
        Run run = paragraph.AddRun(text);
        if (font is not null)
        {
            run.Format.FontAscii = run.Format.FontHighAnsi = run.Format.FontComplexScript = font;
        }

        run.Format.Size = FontSize;
    }

    private Dictionary<Comment, List<Comment>> replies = [];

    private void AddComments(bool includeResolved, CancellationToken cancellationToken)
    {
        CommentExport places = new(layout, [], null, includeResolved, cancellationToken: cancellationToken);
        replies = Replies(layout.Document);
        int number = 0;
        foreach (Comment comment in layout.Document.Descendants<Comment>())
        {
            if (comment.ParentId is not null || comment.Ancestors().OfType<CommentStory>().FirstOrDefault() is not null || (!includeResolved && comment.Done))
            {
                continue;
            }

            // Word numbers the comments in order, each reply after the comment it answers: [BB1], then its reply [2R1].
            int own = ++number;
            labels[comment] = "Commented [" + comment.Initials + own.ToString(CultureInfo.InvariantCulture) + "]:";
            foreach (Comment reply in RepliesTo(comment))
            {
                labels[reply] = "Commented [" + reply.Initials + (++number).ToString(CultureInfo.InvariantCulture) + "R" + own.ToString(CultureInfo.InvariantCulture) + "]:";
            }

            if (places.Place(comment) is { } placed)
            {
                // The line starts at the end of the commented text, under its line.
                LayoutRect last = placed.Rects[^1];
                Rgba8 color = ColorOf(comment.Author);
                Add(placed.Page, new CommentItem(comment, last.Right, last.Bottom, color, LightOf(color), placed.Rects) { Top = last.Y });
            }
        }
    }

    private void AddRevisions(PageLayout page)
    {
        RevisionItem? previous = null;
        foreach (PageRevisionAnchor placed in page.RevisionAnchors)
        {
            RevisionAnchor anchor = placed.Anchor;
            string? description = anchor.Format is { } format ? Describe(anchor.Node, format) : null;

            // Consecutive paragraphs with the same paragraph change share one balloon, as Word joins them.
            if (previous is { Anchor: { Revision: null, Node: Paragraph } first, Description: { } shown, Last: { } before }
                && anchor is { Revision: null, Node: Paragraph paragraph } && paragraph.PreviousSibling == before && shown == description
                && first.Format!.Author == anchor.Format!.Author)
            {
                previous.Last = paragraph;
                continue;
            }

            bool paragraphFormat = anchor is { Revision: null, Node: Paragraph };
            double y = paragraphFormat ? placed.Baseline - ArrowAbove : placed.Baseline + LineBelow;
            previous = new RevisionItem(anchor, placed.X, y, anchor.Color, description) { Last = anchor.Node as Paragraph, Top = placed.Line.Bounds.Y };
            Add(page, previous);
        }
    }

    private void Add(PageLayout page, Item item)
    {
        if (!items.TryGetValue(page, out List<Item>? list))
        {
            list = [];
            items[page] = list;
        }

        list.Add(item);
    }

    /// <summary>A formatting change in Word's words, without the "Formatted: " Word's label starts with.</summary>
    private string Describe(Node node, FormatRevision format)
    {
        string text = node switch
        {
            Run run => FormatChangeDescriber.Describe(run, format, describe),
            Paragraph paragraph => FormatChangeDescriber.Describe(paragraph, format, describe),
            _ => "Formatted",
        };
        return text.StartsWith("Formatted: ", StringComparison.Ordinal) ? text["Formatted: ".Length..] : "";
    }

    /// <summary>Numbers the document's moves in the order they first appear, noting whether the destination comes first.</summary>
    private void NumberMoves()
    {
        foreach (Inline inline in layout.Document.Descendants<Inline>())
        {
            if (inline.Revision is { Kind: RevisionKind.MoveFrom or RevisionKind.MoveTo, MoveName: { } name } revision && !moves.ContainsKey(name))
            {
                moves[name] = (moves.Count + 1, revision.Kind == RevisionKind.MoveTo);
            }
        }
    }

    /// <summary>The balloon for a tracked change: Word's label, then the text it took out or the formatting it changed.</summary>
    private Box RevisionBalloon(RevisionItem item)
    {
        RevisionAnchor anchor = item.Anchor;
        Rgba8 edge = anchor.Color;
        if (anchor.Revision is { } revision)
        {
            (int Number, bool DestinationFirst)? move = revision.MoveName is { } name && moves.TryGetValue(name, out var found) ? found : null;
            string number = move is { } m ? " [" + m.Number.ToString(CultureInfo.InvariantCulture) + "]" : "";
            if (revision.Kind == RevisionKind.MoveTo)
            {
                return new Box(p => Label(p, "Moved (insertion)" + number), White, edge, null);
            }

            string label = revision.Kind != RevisionKind.MoveFrom ? "Deleted:"
                : move is { } source ? (source.DestinationFirst ? "Moved up" : "Moved down") + number + ":"
                : "Moved:";
            string text = anchor.Text.Replace("\r", "", StringComparison.Ordinal).Replace('\n', ' ');
            string? font = FontOf(anchor.Node);

            // A deleted table row shows its first cell; a button with "..." says there is more, as Word draws it.
            return new Box(p => { Label(p, label); Text(p, " " + text, font); }, White, edge, null) { More = anchor.Node is Row { Cells.Count: > 1 } };
        }

        string description = item.Description ?? "";
        return new Box(p =>
        {
            Label(p, description.Length > 0 ? "Formatted:" : "Formatted");
            if (description.Length > 0)
            {
                Text(p, " " + description, LabelFont);
            }
        }, White, edge, null);
    }

    /// <summary>A comment's balloon, then one for each reply, each filled in its author's light colour.</summary>
    private IEnumerable<Box> CommentBalloons(CommentItem thread)
    {
        foreach (Comment comment in (IEnumerable<Comment>)[thread.Comment, .. RepliesTo(thread.Comment)])
        {
            Rgba8 color = comment == thread.Comment ? thread.Color : ColorOf(comment.Author);
            string label = labels.TryGetValue(comment, out string? found) ? found : "Commented:";
            string text = CommentExport.Contents(comment).Replace('\n', ' ');
            string? font = comment.Story.Descendants<Run>().FirstOrDefault()?.GetEffectiveFormat().FontAscii;
            yield return new Box(p => { Label(p, label); Text(p, " " + text, font); }, LightOf(color), color, comment);
        }
    }

    /// <summary>The font of the text a change took out: its run's, or the paragraph's last run's for a paragraph mark.</summary>
    private static string? FontOf(Node node)
    {
        Run? run = node switch
        {
            Run own => own,
            Paragraph paragraph => paragraph.Runs.LastOrDefault(),
            Row row => row.Descendants<Run>().FirstOrDefault(),
            _ => null,
        };
        return run?.GetEffectiveFormat().FontAscii;
    }

    /// <summary>An author's colour, as the changes in the text show it: the authors in the order their changes first appear.</summary>
    private Rgba8 ColorOf(string author)
    {
        authors ??= ParagraphBridge.AuthorOrder(layout.Document);
        if (!authors.TryGetValue(author, out int index))
        {
            index = authors.Count;
            authors[author] = index;
        }

        return ParagraphBridge.AuthorColors[index % ParagraphBridge.AuthorColors.Length];
    }

    /// <summary>The light fill of an author colour: Word's for its first two, a pale tint of the colour for the others.</summary>
    private static Rgba8 LightOf(Rgba8 color)
    {
        return LightFills.TryGetValue(color, out Rgba8 light) ? light : new Rgba8(Tint(color.R), Tint(color.G), Tint(color.B), 255);

        static byte Tint(byte c) => (byte)Math.Round(255 - ((255 - c) * 0.17));
    }

    /// <summary>Every reply in the thread, in document order.</summary>
    private List<Comment> RepliesTo(Comment first) => replies.TryGetValue(first, out List<Comment>? found) ? found : [];

    /// <summary>Every thread's replies, in document order, under the comment that starts it, found in one pass.</summary>
    private static Dictionary<Comment, List<Comment>> Replies(Document document)
    {
        List<Comment> all = [.. document.Descendants<Comment>()];
        Func<Comment, Comment?> first = CommentExport.Threads(all);
        Dictionary<Comment, List<Comment>> found = [];
        foreach (Comment reply in all)
        {
            if (reply.ParentId is not null && first(reply) is { } thread)
            {
                if (!found.TryGetValue(thread, out List<Comment>? list))
                {
                    found[thread] = list = [];
                }

                list.Add(reply);
            }
        }

        return found;
    }

    /// <summary>One balloon: how its text is written, its fill and edge, the comment it holds (null for a change), and once laid out its text.</summary>
    private sealed record Box(Action<Paragraph> Content, Rgba8 Fill, Rgba8 Edge, Comment? Comment)
    {
        public PageLayout? Text { get; init; }

        /// <summary>Whether the balloon shows only part of the change, with a "..." button at its foot.</summary>
        public bool More { get; init; }

        public double Height => Text is null ? 0 : HeightOf(Text);
    }

    /// <summary>Something with balloons in the pane: where its line starts (on the unscaled page) and its colour.</summary>
    private abstract record Item(double X, double Y, Rgba8 Color)
    {
        /// <summary>The top of the anchor's line, where the balloon's top wants to be.</summary>
        public double Top { get; init; }

        public abstract IEnumerable<Box> Balloons(MarginPane pane);
    }

    /// <summary>A comment thread: the comment, its colours and the lines of its range.</summary>
    private sealed record CommentItem(Comment Comment, double X, double Y, Rgba8 Color, Rgba8 Light, List<LayoutRect> Lines) : Item(X, Y, Color)
    {
        public override IEnumerable<Box> Balloons(MarginPane pane) => pane.CommentBalloons(this);
    }

    /// <summary>A tracked change shown in a balloon, with its formatting described (for a formatting change).</summary>
    private sealed record RevisionItem(RevisionAnchor Anchor, double X, double Y, Rgba8 Color, string? Description) : Item(X, Y, Color)
    {
        /// <summary>Whether the change is to a paragraph's formatting, which Word points at with an arrow instead of a line.</summary>
        public bool IsParagraphFormat => Anchor is { Revision: null, Node: Paragraph };

        /// <summary>For a paragraph change, the last of the consecutive paragraphs the balloon is for.</summary>
        public Paragraph? Last { get; set; }

        public override IEnumerable<Box> Balloons(MarginPane pane) => [pane.RevisionBalloon(this)];
    }
}
