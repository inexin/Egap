using System.Numerics;

using Egami.Fonts.Layout;

namespace Egap.Documents.Layout;

/// <summary>How <see cref="Document.Layout(LayoutOptions?)"/> lays a document out.</summary>
public sealed class LayoutOptions
{
    /// <summary>Where fonts come from; <see cref="FontSettings.Default"/> when null.</summary>
    public FontSettings? Fonts { get; init; }

    /// <summary>
    /// Whether layout fails loudly instead of degrading: a <see cref="LayoutException"/> naming the node is thrown when text
    /// runs past its column or an object, table row or paragraph past its page area, when a character has no glyph in any
    /// font, or when a font the document names has no stand-in but the last resort. Off by default, so converting someone
    /// else's file never fails on its content.
    /// </summary>
    public bool Strict { get; init; }

    /// <summary>
    /// Called once for each <see cref="LayoutWarning"/> when the layout is done, as <see cref="DocumentLayout.Warnings"/>
    /// lists them: the way to hear of them when the layout is not kept, as when a document is saved as PDF.
    /// </summary>
    public Action<LayoutWarning>? OnWarning { get; init; }

    /// <summary>
    /// How tracked changes show; <see cref="RevisionView.Final"/> by default. <see cref="RevisionView.Original"/> lays out a
    /// copy of the document with its changes rejected, so the layout's boxes and <see cref="DocumentLayout.Document"/> are
    /// that copy's.
    /// </summary>
    public RevisionView RevisionView { get; init; }

    /// <summary>
    /// Which tracked changes <see cref="RevisionView.Markup"/> moves out of the text into balloons; none by default
    /// (<see cref="RevisionBalloons.Inline"/>). With <see cref="RevisionBalloons.Revisions"/>, deleted text is left out of
    /// the lines. The balloons themselves are drawn in the PDF export's margin pane.
    /// </summary>
    public RevisionBalloons RevisionBalloons { get; init; }

    /// <summary>
    /// The hyphenation dictionaries automatic hyphenation looks words up in, by each run's language;
    /// <see cref="HyphenationDictionaries.BuiltIn"/> by default. Words are hyphenated only where the document asks for it
    /// (<see cref="DocumentSettings.AutoHyphenation"/>, and not in paragraphs with
    /// <see cref="ParagraphFormat.SuppressAutoHyphens"/>), with its limit of lines in a row, hyphenation zone and capitals
    /// setting. Text in a language without a dictionary is not hyphenated, and a <see cref="LayoutWarning"/> of kind
    /// <see cref="LayoutWarningKind.HyphenationDictionaryMissing"/> names the language. Null hyphenates only at optional
    /// hyphens (U+00AD) in the text.
    /// </summary>
    public HyphenationDictionaries? Hyphenation { get; init; } = HyphenationDictionaries.BuiltIn;

    /// <summary>
    /// How paragraphs are broken into lines: <see cref="LineFill.Greedy"/> (the default) fills each line as far as it goes,
    /// as Word does; <see cref="LineFill.Optimal"/> chooses the breaks that suit the whole paragraph best, as TeX does, for
    /// more even spacing in justified text at some cost in speed, and with lines that differ from Word's.
    /// <see cref="LineFill.Balanced"/> evens out the lines of paragraphs of up to 6 lines, such as headings.
    /// </summary>
    public LineFill LineFill { get; init; }

    /// <summary>
    /// Whether the pages are drawn on the document's <see cref="Document.PageColor"/> (and the fill effect a DOCX background
    /// gives it) when <see cref="PageLayout.Draw(Egami.Drawing.Canvas)"/>, <see cref="PageLayout.Render"/> and a PDF export
    /// draw them; on by default. False leaves the pages white, as Word prints them unless its "Print background colors and
    /// images" option is on.
    /// </summary>
    public bool DrawPageColor { get; init; } = true;
}

/// <summary>
/// A document laid out into pages (Phase 6 design Q11 and Q13): an immutable snapshot, each page a tree of boxes linked to
/// the model nodes they show. An edit to the document needs a new layout.
/// </summary>
public sealed class DocumentLayout
{
    private Dictionary<Node, List<(PageLayout Page, LayoutBox Box)>>? index;

    internal DocumentLayout(Document document, IReadOnlyList<PageLayout> pages, IReadOnlyList<FontSubstitution> substitutions)
    {
        Document = document;
        Pages = pages;
        FontSubstitutions = substitutions;
        Warnings = [];
    }

    /// <summary>The document laid out.</summary>
    public Document Document { get; }

    /// <summary>The pages in order.</summary>
    public IReadOnlyList<PageLayout> Pages { get; }

    /// <summary>The fonts used in place of the ones the document asked for, each once.</summary>
    public IReadOnlyList<FontSubstitution> FontSubstitutions { get; }

    /// <summary>What was laid out differently from what the document asks for, in page order; empty when nothing was.</summary>
    public IReadOnlyList<LayoutWarning> Warnings { get; internal set; }

    /// <summary>The boxes that show <paramref name="node"/>, with their pages, in page order; empty when it is not laid out.</summary>
    public IReadOnlyList<(PageLayout Page, LayoutBox Box)> FindBoxes(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (index is null)
        {
            Dictionary<Node, List<(PageLayout, LayoutBox)>> built = [];
            foreach (PageLayout page in Pages)
            {
                foreach (LayoutBox box in page.Boxes.SelectMany(b => b.Descendants()))
                {
                    if (box.Node is { } shown)
                    {
                        if (!built.TryGetValue(shown, out List<(PageLayout, LayoutBox)>? list))
                        {
                            list = [];
                            built[shown] = list;
                        }

                        list.Add((page, box));
                    }
                }
            }

            index = built;
        }

        return index.TryGetValue(node, out List<(PageLayout, LayoutBox)>? found) ? found : [];
    }

    /// <summary>The text position nearest the point (in points from the page's top left), or null on a page without text.</summary>
    public DocumentPosition? HitTest(PageLayout page, double x, double y)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (!Pages.Contains(page))
        {
            throw new ArgumentException("The page is not one of this layout's.", nameof(page));
        }

        return LayoutInteraction.HitTest(page, x, y);
    }

    /// <summary>Where the caret for <paramref name="position"/> is drawn: its page and a rectangle a point wide, the line's height.</summary>
    public PageRect? GetCaret(DocumentPosition position)
    {
        return LayoutInteraction.Caret(this, position);
    }

    /// <summary>The rectangles that show the text from <paramref name="start"/> to <paramref name="end"/> selected, line by line across columns and pages.</summary>
    public IReadOnlyList<PageRect> GetSelectionRects(DocumentPosition start, DocumentPosition end)
    {
        return LayoutInteraction.Selection(this, start, end);
    }

    /// <summary>
    /// The rectangles an inline's text covers, line by line across pages: a hyperlink's areas, a comment's anchor. Empty for
    /// an inline with no laid-out text.
    /// </summary>
    public IReadOnlyList<PageRect> GetTextRects(Inline node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return LayoutInteraction.TextRects(this, node);
    }

    /// <summary>The model inline and the offset in its text a position falls in, or null at a paragraph's end or in its list label.</summary>
    public (Inline Node, int Offset)? Locate(DocumentPosition position)
    {
        return LayoutInteraction.Locate(this, position);
    }

    /// <summary>The page <paramref name="node"/> starts on, or null when it is not laid out.</summary>
    public PageLayout? PageOf(Node node)
    {
        IReadOnlyList<(PageLayout Page, LayoutBox Box)> boxes = FindBoxes(node);
        return boxes.Count == 0 ? null : boxes[0].Page;
    }
}

/// <summary>One laid-out page: its size, its number as printed, and its areas.</summary>
public sealed class PageLayout
{
    internal PageLayout(int index, string number, Section section, double width, double height, IReadOnlyList<LayoutBox> boxes)
    {
        Index = index;
        Number = number;
        Section = section;
        Width = width;
        Height = height;
        Boxes = boxes;
    }

    /// <summary>The page's place in the document, from 0.</summary>
    public int Index { get; }

    /// <summary>The page number as the document prints it (with the section's restart and number style).</summary>
    public string Number { get; }

    /// <summary>The section the page belongs to.</summary>
    public Section Section { get; }

    /// <summary>
    /// Whether this is a blank page the layout added so a section starts on an odd or even page, as Word does for an odd or
    /// even page section break. Such a page holds only its header and footer.
    /// </summary>
    public bool IsInserted { get; internal init; }

    /// <summary>The page number as a number, before <see cref="NumberStyle"/> writes it.</summary>
    internal int NumberValue { get; init; }

    /// <summary>How the section writes its page numbers.</summary>
    internal NumberStyle NumberStyle { get; init; } = NumberStyle.Decimal;

    /// <summary>The page width in points.</summary>
    public double Width { get; }

    /// <summary>The page height in points.</summary>
    public double Height { get; }

    /// <summary>The page's areas: header, body columns, notes and footer, then floating objects.</summary>
    public IReadOnlyList<LayoutBox> Boxes { get; }

    /// <summary>
    /// Whether the page is drawn with change bars beside lines with tracked changes (<see cref="RevisionView.Markup"/> and
    /// <see cref="RevisionView.Simple"/>).
    /// </summary>
    internal bool ChangeBars { get; set; }

    /// <summary>Which tracked changes the page shows in balloons, with an anchor mark where each is (<see cref="LayoutOptions.RevisionBalloons"/>).</summary>
    internal RevisionBalloons Balloons { get; set; }

    /// <summary>Whether drawing the page draws the document's page colour under it (<see cref="LayoutOptions.DrawPageColor"/>).</summary>
    internal bool DrawPageColor { get; set; } = true;

    /// <summary>
    /// The places on this page of the tracked changes shown in balloons, in reading order (body, then notes, headers and
    /// footers as the boxes come): where each balloon's connector starts.
    /// </summary>
    internal IReadOnlyList<PageRevisionAnchor> RevisionAnchors => revisionAnchors ??= FindRevisionAnchors();

    private IReadOnlyList<PageRevisionAnchor>? revisionAnchors;

    // The lines inside turned or scaled boxes and rotated shapes, with the transform the page draws each under.
    private Dictionary<LineBox, Matrix3x2>? transforms;

    internal bool TryGetTransform(LineBox line, out Matrix3x2 transform)
    {
        if (transforms is null)
        {
            Dictionary<LineBox, Matrix3x2> found = [];
            foreach (LayoutBox box in Boxes)
            {
                FindTransforms(box, Matrix3x2.Identity, found);
            }

            transforms = found;
        }

        return transforms.TryGetValue(line, out transform);
    }

    /// <summary>Where <paramref name="rect"/>, given where <paramref name="line"/> was laid out, shows on the page.</summary>
    internal LayoutRect Shown(LineBox line, LayoutRect rect)
    {
        if (!TryGetTransform(line, out Matrix3x2 transform))
        {
            return rect;
        }

        Vector2 a = Vector2.Transform(new Vector2((float)rect.X, (float)rect.Y), transform);
        Vector2 b = Vector2.Transform(new Vector2((float)rect.Right, (float)rect.Y), transform);
        Vector2 c = Vector2.Transform(new Vector2((float)rect.X, (float)rect.Bottom), transform);
        Vector2 d = Vector2.Transform(new Vector2((float)rect.Right, (float)rect.Bottom), transform);
        Vector2 low = Vector2.Min(Vector2.Min(a, b), Vector2.Min(c, d));
        Vector2 high = Vector2.Max(Vector2.Max(a, b), Vector2.Max(c, d));
        return new LayoutRect(low.X, low.Y, high.X - low.X, high.Y - low.Y);
    }

    private static void FindTransforms(LayoutBox box, Matrix3x2 transform, Dictionary<LineBox, Matrix3x2> found)
    {
        // As PageDrawing draws them.
        switch (box)
        {
            case LineBox line when !transform.IsIdentity:
                found[line] = transform;
                break;
            case TurnedBox turned:
                transform = Turn(turned.Angle, turned.Bounds) * Matrix3x2.CreateTranslation(0, (float)turned.Down) * transform;
                break;
            case ObjectBox { Children.Count: > 0 } drawn when PageDrawing.TurnOf(drawn) is var degrees && degrees != 0:
                transform = Turn(degrees, drawn.Bounds) * transform;
                break;
            case ScaledBox scaled:
                transform = Matrix3x2.CreateScale((float)scaled.Scale, new Vector2((float)scaled.Bounds.X, (float)scaled.Bounds.Y)) * transform;
                break;
        }

        foreach (LayoutBox child in box.Children)
        {
            FindTransforms(child, transform, found);
        }
    }

    /// <summary>A turn clockwise about the middle of <paramref name="r"/>.</summary>
    private static Matrix3x2 Turn(double degrees, LayoutRect r) =>
        Matrix3x2.CreateRotation((float)(degrees * Math.PI / 180), new Vector2((float)(r.X + (r.Width / 2)), (float)(r.Y + (r.Height / 2))));

    private List<PageRevisionAnchor> FindRevisionAnchors()
    {
        List<PageRevisionAnchor> found = [];
        if (Balloons == RevisionBalloons.Inline)
        {
            return found;
        }

        foreach (LineBox line in Boxes.SelectMany(b => b.Descendants()).OfType<LineBox>())
        {
            if (line.Content.Anchors is not { Count: > 0 } anchors)
            {
                continue;
            }

            int start = line.Line.Start;
            int end = line.Line.End;
            bool last = LayoutInteraction.IsLast(line);
            foreach (RevisionAnchor anchor in anchors)
            {
                // An anchor between two lines belongs to the line it starts, unless it is at the paragraph's end.
                if ((anchor.Index >= start && anchor.Index < end) || (last && anchor.Index >= end) || (start == end && anchor.Index == start))
                {
                    double x = line.Bounds.X + LayoutInteraction.CaretX(line.Line, Math.Clamp(anchor.Index, start, end));
                    double y = line.Baseline;
                    if (TryGetTransform(line, out Matrix3x2 drawn))
                    {
                        Vector2 shown = Vector2.Transform(new Vector2((float)x, (float)y), drawn);
                        (x, y) = (shown.X, shown.Y);
                    }

                    found.Add(new PageRevisionAnchor(anchor, line, x, y));
                }
            }
        }

        return found;
    }

    /// <summary>
    /// Draws the page onto <paramref name="canvas"/> with its top left corner at the canvas's origin, one canvas unit to the
    /// point: any Egami canvas, such as a raster, an SVG or, through PdfExport, a PDF page.
    /// </summary>
    public void Draw(Egami.Drawing.Canvas canvas)
    {
        Draw(canvas, null);
    }

    /// <summary>
    /// Draws the page as <see cref="Draw(Egami.Drawing.Canvas)"/> does, telling <paramref name="observer"/> where each box's
    /// drawing starts and ends and which drawing is decoration, so a canvas can group what it writes (PDF tags, for one).
    /// </summary>
    public void Draw(Egami.Drawing.Canvas canvas, LayoutDrawObserver? observer)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        PageDrawing.Draw(this, canvas, observer, DrawPageColor);
    }

    /// <summary>Draws the page, with the document's page colour under it only when <paramref name="pageColor"/>.</summary>
    internal void Draw(Egami.Drawing.Canvas canvas, LayoutDrawObserver? observer, bool pageColor)
    {
        PageDrawing.Draw(this, canvas, observer, pageColor);
    }

    /// <summary>
    /// The page drawn on white at <paramref name="dpi"/> dots per inch, on the document's page colour unless the layout was made
    /// with <see cref="LayoutOptions.DrawPageColor"/> off.
    /// </summary>
    public Egami.Raster<Egami.Pixels.Rgba8> Render(double dpi = 96)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dpi);
        double scale = dpi / 72;

        // A page laid out turned (an XSL-FO page master's reference-orientation) is shown turned back.
        int turn = Section.PageTurn;
        bool sideways = turn is 90 or 270;
        double shownWidth = sideways ? Height : Width, shownHeight = sideways ? Width : Height;
        Egami.Raster<Egami.Pixels.Rgba8> raster = Egami.Raster.Create(Math.Max(1, (int)Math.Ceiling(shownWidth * scale)), Math.Max(1, (int)Math.Ceiling(shownHeight * scale)), new Egami.Pixels.Rgba8(255, 255, 255, 255));
        using Egami.Drawing.RasterCanvas<Egami.Pixels.Rgba8> canvas = new(raster);
        canvas.Scale((float)scale, (float)scale);
        if (turn != 0)
        {
            // Turn about the shown page's centre, then move the laid-out page's centre onto it.
            canvas.Translate((float)(shownWidth / 2), (float)(shownHeight / 2));
            canvas.Rotate(-turn);
            canvas.Translate((float)(-Width / 2), (float)(-Height / 2));
        }

        Draw(canvas);
        return raster;
    }

    /// <summary>The body text's lines on this page, in reading order.</summary>
    public IEnumerable<LineBox> BodyLines => Boxes.OfType<AreaBox>().Where(a => a.Area == PageArea.Body).SelectMany(a => a.Descendants()).OfType<LineBox>();
}
