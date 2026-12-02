using Egap.Pdf;

namespace Egap.Documents.Pdf;

/// <summary>
/// One analysed page as the converters from PDF see it: everything in displayed page points (origin at the top left of the
/// page as a viewer shows it, its <c>/Rotate</c> applied, y down). It holds the layout analysis's blocks, tables and figures,
/// and, made when first read, the text as styled runs, the painted paths as classified shapes, the link annotations, and
/// whether the page is a scan. PDF to Word reads its scan, and its bars and links through the same tests, from here; PDF to
/// Excel and PowerPoint build on the rest.
/// </summary>
internal sealed class PageScene
{
    private IReadOnlyList<SceneTextRun>? text;
    private IReadOnlyList<SceneShape>? shapes;
    private IReadOnlyList<SceneLink>? links;
    private IReadOnlyList<SceneRule>? rules;
    private (PageImage? Image, bool Done) scan;

    private PageScene(PageDraft draft)
    {
        Draft = draft;
    }

    /// <summary>The scene of an analysed page.</summary>
    public static PageScene Of(PageDraft draft)
    {
        return new PageScene(draft);
    }

    /// <summary>The layout analysis the scene is made from.</summary>
    public PageDraft Draft { get; }

    /// <summary>What was read from the page: glyphs, lines, paths, images, shadings and annotations.</summary>
    public PageContent Content => Draft.Content;

    /// <summary>The page's index, from 0.</summary>
    public int Index => Content.Index;

    /// <summary>The displayed page's width in points.</summary>
    public double Width => Content.Width;

    /// <summary>The displayed page's height in points.</summary>
    public double Height => Content.Height;

    /// <summary>The page's <c>/Rotate</c> in quarter turns clockwise, 0 to 3; everything in the scene already has it applied.</summary>
    public int QuarterTurns => Content.QuarterTurns;

    /// <summary>The displayed page: (0, 0) to (<see cref="Width"/>, <see cref="Height"/>).</summary>
    public PageBox Bounds => Content.Bounds;

    /// <summary>The text blocks the analysis found, with their roles and lines.</summary>
    public IReadOnlyList<BlockDraft> Blocks => Draft.Blocks;

    /// <summary>The tables the analysis found, with their cells, spans and header rows.</summary>
    public IReadOnlyList<TableDraft> Tables => Draft.Tables;

    /// <summary>The figures the analysis found.</summary>
    public IReadOnlyList<FigureDraft> Figures => Draft.Figures;

    /// <summary>The images on the page, in painting order.</summary>
    public IReadOnlyList<PageImage> Images => Content.Images;

    /// <summary>The shadings (<c>sh</c>) on the page, in painting order.</summary>
    public IReadOnlyList<PageShading> Shadings => Content.Shadings;

    /// <summary>Every line of text on the page (artifacts too) as runs of one style, in content order.</summary>
    public IReadOnlyList<SceneTextRun> Text => text ??= SceneTextRun.Runs(Content.Lines);

    /// <summary>The painted paths in painting order, each with its kind and role.</summary>
    public IReadOnlyList<SceneShape> Shapes => shapes ??= SceneShapes.Classify(this);

    /// <summary>The level and upright lines drawn on the page: table rules and lines outside tables, as <see cref="SceneRule"/>s.</summary>
    public IReadOnlyList<SceneRule> Rules => rules ??= SceneRule.Of(Shapes);

    /// <summary>The link annotations that go somewhere: a URI or a page of the document.</summary>
    public IReadOnlyList<SceneLink> Links => links ??= [.. Content.Annotations.Where(SceneLink.GoesSomewhere)
        .Select(a => new SceneLink(a.Box, a.Uri, a.TargetPage, a.TargetTop, a))];

    /// <summary>The filled shape behind the whole page (a page colour), or null.</summary>
    public SceneShape? Background => Shapes.LastOrDefault(s => s.Role == SceneShapeRole.Background);

    /// <summary>The image the page is a scan of, when it has no text of its own and one image covers most of it; null otherwise.</summary>
    public PageImage? Scan
    {
        get
        {
            if (!scan.Done)
            {
                scan = (ScanOf(Content), true);
            }

            return scan.Image;
        }
    }

    /// <summary>
    /// The fill painted behind a table cell: the last cell fill under the middle of its box, as a viewer would show it; null
    /// for a cell with none.
    /// </summary>
    public SceneShape? FillOf(CellDraft cell)
    {
        PageBox box = cell.Box;
        if (box.IsEmpty)
        {
            return null;
        }

        return Shapes.LastOrDefault(s => s.Role == SceneShapeRole.CellFill && s.Bounds.Contains(box.CenterX, box.CenterY));
    }

    /// <summary>
    /// How lines sit across a box such as a table cell: <see cref="SceneAlignment.Center"/> when most are as far from both
    /// sides (and not touching them), <see cref="SceneAlignment.Right"/> when most end at its right side and start well in,
    /// <see cref="SceneAlignment.Left"/> otherwise (a full justified line counts as left).
    /// </summary>
    public static SceneAlignment AlignmentIn(IReadOnlyList<PageLine> lines, PageBox box)
    {
        int left = 0, center = 0, right = 0;
        double tolerance = Math.Max(2, box.Width * 0.04);
        foreach (PageLine line in lines)
        {
            double before = line.Box.Left - box.Left, after = box.Right - line.Box.Right;
            if (before > tolerance && after > tolerance && Math.Abs(before - after) <= tolerance)
            {
                center++;
            }
            else if (after <= tolerance && before > after + tolerance)
            {
                right++;
            }
            else
            {
                left++;
            }
        }

        return center > left && center >= right ? SceneAlignment.Center : right > left && right > center ? SceneAlignment.Right : SceneAlignment.Left;
    }

    /// <summary>The image a page is a scan of: no text but artifacts and spaces, and one image over 60 % of the page or more.</summary>
    internal static PageImage? ScanOf(PageContent content)
    {
        if (content.Glyphs.Any(g => !g.IsArtifact && !g.IsSpace))
        {
            return null;
        }

        double area = content.Width * content.Height;
        return content.Images.Where(i => i.Bounds.Intersect(content.Bounds).Area >= area * 0.6).MaxBy(i => i.Bounds.Area);
    }

    public override string ToString()
    {
        return $"Page {Index + 1}: {Blocks.Count} blocks, {Tables.Count} tables, {Figures.Count} figures, {Content.Paths.Count} paths";
    }
}

/// <summary>Where lines of text sit across the box that holds them.</summary>
internal enum SceneAlignment
{
    /// <summary>At the left side, or across the whole box.</summary>
    Left = 0,

    /// <summary>In the middle.</summary>
    Center = 1,

    /// <summary>At the right side.</summary>
    Right = 2,
}

/// <summary>A link annotation that goes somewhere: its box on the displayed page, and its URI or target page and that page's displayed top.</summary>
internal sealed record SceneLink(PageBox Box, string? Uri, int? TargetPage, double? TargetTop, PageAnnotation Annotation)
{
    /// <summary>Whether an annotation is a link that goes somewhere: a URI or a page of the document.</summary>
    public static bool GoesSomewhere(PageAnnotation annotation)
    {
        return annotation.Subtype == "Link" && (annotation.Uri is not null || annotation.TargetPage is not null);
    }
}
