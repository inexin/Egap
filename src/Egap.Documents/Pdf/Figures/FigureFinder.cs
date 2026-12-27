using Egami.Drawing;

using Egap.Pdf;

namespace Egap.Documents.Pdf;

/// <summary>
/// Figures (design Q7, Build Plan task 9). Images are figures with their original bytes kept (the XObject stream or inline
/// image, its filters, colour space, soft mask and placement, all in <see cref="PageImage"/>). Vector graphics that are not
/// table rules, underlines, separators or backgrounds are grouped by overlap and nearness, and a group big enough is a
/// figure; images and drawings that touch are one figure. Short text inside a figure (axis labels, callouts) belongs to it.
/// A figure whose content is all artifacts is decorative. <see cref="Record"/> draws a figure's region as an Egami Picture
/// through Phase 4's renderer, which a writer turns into a PNG or SVG.
/// </summary>
internal static class FigureFinder
{
    /// <summary>How near, in points, two pieces of a drawing must be to belong to one figure.</summary>
    private const double Near = 6;

    /// <summary>The least width and height, in points, of a vector figure.</summary>
    private const double Least = 24;

    /// <summary>From this many parts on a page, those near one another are looked up in a tree; fewer are compared pair by pair.</summary>
    private const int Indexed = 1024;

    /// <summary>
    /// How many times lines may be looked at to tell backgrounds, and again to find figure labels, on one page. Paths left
    /// when it is spent count as drawing, and figures left take no labels.
    /// </summary>
    private const long MaxLineLooks = 50_000_000;

    /// <summary>
    /// The figures of a page whose tables are already found (<paramref name="tables"/>): their images and paths, and the
    /// glyphs inside them; <paramref name="glyphs"/> are the content glyphs not yet placed, and <paramref name="found"/> the
    /// figures earlier stages found.
    /// </summary>
    public static List<FigureDraft> Find(PageContent content, IReadOnlyList<PageGlyph> glyphs, IReadOnlyList<TableDraft> tables, IReadOnlyList<FigureDraft>? found = null,
        CancellationToken cancellationToken = default)
    {
        // Images and drawings an earlier stage placed (tags, a region detector) are not looked at again.
        HashSet<PageImage> usedImages = new((found ?? []).SelectMany(f => f.Images), ReferenceEqualityComparer.Instance);
        HashSet<PagePath> usedPaths = new((found ?? []).SelectMany(f => f.Paths), ReferenceEqualityComparer.Instance);
        List<PageLine> lines = PageReader.Lines(glyphs);
        Heights heights = new(lines);
        long looks = MaxLineLooks;
        List<(PageBox Box, PageImage? Image, PagePath? Path)> parts = [];
        foreach (PageImage image in content.Images.Where(i => !usedImages.Contains(i)))
        {
            PageBox shown = image.Shown;
            // An image wholly off the page is no figure of it.
            if (shown.Width >= 4 && shown.Height >= 4 && !shown.Intersect(content.Bounds).IsEmpty && !Background(shown, content, heights, ref looks))
            {
                parts.Add((shown.Intersect(content.Bounds), image, null));
            }
        }

        List<PageBox> rules = BlockBuilder.Rules(content.Paths);
        foreach (PagePath path in content.Paths.Where(p => !usedPaths.Contains(p)))
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Paths in tables are the tables'; backgrounds and page frames of half the page or more join nothing.
            if (path.Bounds.Area >= content.Bounds.Area * 0.5
                || tables.Any(t => !Grow(t.Box, 6).Intersect(path.Bounds).IsEmpty && Grow(t.Box, 6).Contains(path.Bounds.CenterX, path.Bounds.CenterY))
                || Background(path.Bounds, content, heights, ref looks))
            {
                continue;
            }

            // Only what lands on the page counts: a path drawn far past its edge is cut to it.
            PageBox onPage = path.Bounds.Intersect(content.Bounds);
            if (!onPage.IsEmpty)
            {
                parts.Add((onPage, null, path));
            }
        }

        // Parts that touch or come within a few points of each other are one drawing.
        int[] parent = [.. Enumerable.Range(0, parts.Count)];
        Join([.. parts.Select(p => p.Box)], parent, cancellationToken);

        List<FigureDraft> figures = [];
        foreach (IGrouping<int, int> group in Enumerable.Range(0, parts.Count).GroupBy(i => Find(parent, i)))
        {
            List<(PageBox Box, PageImage? Image, PagePath? Path)> members = [.. group.Select(i => parts[i])];
            PageBox box = PageBox.Around(members.Select(m => m.Box));
            bool hasImage = members.Any(m => m.Image is not null);

            // Rules on their own (underlines, separators, borders, the grid of a table) are left to text and tables; a lone shaded box is a
            // background; anything else drawn needs some size.
            bool rulesOnly = members.All(m => m.Path is PagePath p && Thin(p.Bounds));
            bool shadedBox = members.Count == 1 && members[0].Path is { Filled: true } lone && !lone.Segments.Any(x => x.Verb == PdfPathVerb.CurveTo);
            // Drawings around most of a table are its shading and frame.
            bool aroundTable = tables.Any(t => t.Box.Intersect(box) is { IsEmpty: false } common && common.Area >= t.Box.Area * 0.5 && common.Area >= box.Area * 0.5);
            if (!hasImage && (rulesOnly || shadedBox || aroundTable || box.Width < Least || box.Height < Least))
            {
                continue;
            }

            FigureDraft figure = new(box);
            figure.Images.AddRange(members.Select(m => m.Image).OfType<PageImage>());
            figure.Paths.AddRange(members.Select(m => m.Path).OfType<PagePath>());
            figure.Decorative = figure.Images.All(i => i.IsArtifact) && figure.Paths.All(p => p.IsArtifact);
            figures.Add(figure);
        }

        // Lines inside a figure are its labels, and so are short ones, or runs of short words, just outside it (axis labels, a
        // legend); the figure's box
        // grows to take them in.
        HashSet<PageLine> taken = new(ReferenceEqualityComparer.Instance);
        looks = MaxLineLooks;
        double largest = lines.Count == 0 ? 0 : lines.Max(l => l.Size);
        foreach (FigureDraft figure in figures)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PageBox inner = Grow(figure.Box, 2);

            // Only lines level with the figure, or a line and a half above or below it, can be its labels.
            double reach = Math.Max(2, largest * 1.5);
            (int from, int to) = heights.Between(figure.Box.Top - reach, figure.Box.Bottom + reach);
            if (to - from > looks)
            {
                break;
            }

            looks -= to - from;
            foreach (PageLine line in heights.InOrder(from, to))
            {
                if (taken.Contains(line))
                {
                    continue;
                }

                bool inside = inner.Contains(line.Box.CenterX, line.Box.CenterY) && line.Box.Width <= figure.Box.Width * 0.9 + 1;
                bool labels = line.Words.Count <= 4 || line.Words.Average(w => w.Text.Length) <= 6;
                bool beside = labels && Grow(figure.Box, line.Size * 1.5).Contains(line.Box.CenterX, line.Box.CenterY)
                    && line.Box.Left >= figure.Box.Left - line.Size && line.Box.Right <= figure.Box.Right + line.Size;
                if (inside || beside)
                {
                    figure.Lines.Add(line);
                    taken.Add(line);
                }
            }

            figure.Box = figure.Lines.Aggregate(figure.Box, (box, line) => box.Union(line.Box));
        }

        figures.RemoveAll(TextBox);
        return figures;
    }

    /// <summary>
    /// Whether a "figure" is really text in a box: no picture and no curves, only boxes and rules, around text that fills it
    /// (a framed note, a shaded banner, a screen drawn as text): its lines cover a quarter of the box, or three lines of four
    /// words or more cover an eighth of it.
    /// </summary>
    private static bool TextBox(FigureDraft figure)
    {
        if (figure.Images.Count > 0 || figure.Paths.Any(p => p.Segments.Any(s => s.Verb == PdfPathVerb.CurveTo)) || figure.Lines.Count == 0)
        {
            return false;
        }

        double share = figure.Lines.Sum(l => l.Box.Area) / Math.Max(figure.Box.Area, 1);
        return share >= 0.25 || (figure.Lines.Count(l => l.Words.Count >= 4) >= 3 && share >= 0.12);
    }

    /// <summary>
    /// Whether an image or a drawing sits in a text line, as an icon or a symbol does: no taller than one and a half lines and
    /// on the same baseline band as text beside it.
    /// </summary>
    public static bool InLine(FigureDraft figure, IEnumerable<PageLine> lines)
    {
        return lines.Any(l => figure.Box.Height <= l.Size * 1.5 && Math.Min(l.Box.Bottom, figure.Box.Bottom) - Math.Max(l.Box.Top, figure.Box.Top) > figure.Box.Height * 0.5
            && l.Words.Any(w => w.Box.Right <= figure.Box.Left + 1 || w.Box.Left >= figure.Box.Right - 1));
    }

    /// <summary>Whether text runs beside a figure on the same band, so the figure floats with text wrapped around it.</summary>
    public static bool Wrapped(FigureDraft figure, IEnumerable<PageLine> lines)
    {
        return lines.Count(l => l.Box.CenterY > figure.Box.Top && l.Box.CenterY < figure.Box.Bottom && (l.Box.Right < figure.Box.Left || l.Box.Left > figure.Box.Right)) >= 2;
    }

    /// <summary>A figure's region of the page as an Egami Picture, drawn by Phase 4's renderer: vectors stay vectors.</summary>
    public static Egami.Drawing.Picture Record(PdfPage page, FigureDraft figure)
    {
        RectF region = new((float)figure.Box.Left, (float)figure.Box.Top, (float)Math.Max(figure.Box.Width, 1), (float)Math.Max(figure.Box.Height, 1));
        return page.ToPicture(new PdfRenderOptions { Region = region, Annotations = PdfAnnotationRendering.None });
    }

    /// <summary>Whether a box is a background: a filled area behind text lines (a shaded box, a page colour) with text inside it.</summary>
    private static bool Background(PageBox box, PageContent content, Heights heights, ref long looks)
    {
        if (box.Area >= content.Bounds.Area * 0.9)
        {
            return true;
        }

        (int from, int to) = heights.Between(box.Top, box.Bottom);
        if (to - from < 3 || to - from > looks)
        {
            return false;
        }

        looks -= to - from;
        int inside = 0;
        double widths = 0;
        for (int i = from; i < to; i++)
        {
            PageBox line = heights[i];
            if (box.Contains(line.CenterX, line.CenterY))
            {
                inside++;
                widths += line.Width;
            }
        }

        return inside >= 3 && widths / inside > box.Width * 0.5;
    }

    /// <summary>Whether a box is a thin horizontal or vertical line: a rule of a table, a frame or a separator.</summary>
    private static bool Thin(PageBox box)
    {
        return (box.Height < 2.5 && box.Width > box.Height) || (box.Width < 2.5 && box.Height > box.Width);
    }

    private static PageBox Grow(PageBox box, double by)
    {
        return new(box.Left - by, box.Top - by, box.Right + by, box.Bottom + by);
    }

    /// <summary>Joins the parts that touch or come within <see cref="Near"/> of each other.</summary>
    private static void Join(PageBox[] boxes, int[] parent, CancellationToken cancellationToken)
    {
        int[] byLeft = [.. Enumerable.Range(0, boxes.Length).OrderBy(i => boxes[i].Left)];
        Reach? reach = boxes.Length >= Indexed ? new Reach(boxes, parent) : null;
        for (int k = 0; k < byLeft.Length; k++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int one = byLeft[k];
            if (reach is not null)
            {
                reach.Join(one);
                continue;
            }

            PageBox a = Grow(boxes[one], Near);
            for (int m = k + 1; m < byLeft.Length && boxes[byLeft[m]].Left <= a.Right; m++)
            {
                if (!a.Intersect(boxes[byLeft[m]]).IsEmpty)
                {
                    parent[Find(parent, byLeft[m])] = Find(parent, one);
                }
            }
        }
    }

    /// <summary>
    /// The parts taken so far, from the left, in a tree by height: each span knows how far right and how high and low its
    /// parts reach, and whether they all belong to one drawing, which then need not be looked into again.
    /// </summary>
    private sealed class Reach
    {
        private const int None = -1;
        private const int Mixed = -2;

        private readonly PageBox[] _boxes;
        private readonly int[] _parent;
        private readonly int[] _place;
        private readonly (double Top, double Bottom, double Right, int Group)[] _spans;
        private readonly int _leaves;
        private readonly int[] _byTop;

        public Reach(PageBox[] boxes, int[] parent)
        {
            _boxes = boxes;
            _parent = parent;
            _byTop = [.. Enumerable.Range(0, boxes.Length).OrderBy(i => boxes[i].Top)];
            _place = new int[boxes.Length];
            for (int i = 0; i < _byTop.Length; i++)
            {
                _place[_byTop[i]] = i;
            }

            _leaves = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)boxes.Length);
            _spans = new (double, double, double, int)[2 * _leaves];
            Array.Fill(_spans, (double.MaxValue, double.MinValue, double.MinValue, None));
        }

        /// <summary>Joins a part with those taken before it that it touches, and takes it.</summary>
        public void Join(int one)
        {
            Visit(1, one);
            PageBox box = _boxes[one];
            int i = _leaves + _place[one];
            _spans[i] = (box.Top, box.Bottom, box.Right, one);
            for (i /= 2; i > 0; i /= 2)
            {
                Combine(i);
            }
        }

        private void Visit(int i, int one)
        {
            (double top, double bottom, double right, int group) = _spans[i];
            PageBox box = _boxes[one];
            if (group == None || right + Near < box.Left || top - Near > box.Bottom || bottom + Near < box.Top
                || (group != Mixed && Find(_parent, group) == Find(_parent, one)))
            {
                return;
            }

            if (i >= _leaves)
            {
                if (!Grow(_boxes[group], Near).Intersect(box).IsEmpty)
                {
                    _parent[Find(_parent, one)] = Find(_parent, group);
                }

                return;
            }

            Visit(2 * i, one);
            Visit((2 * i) + 1, one);
            Combine(i);
        }

        private void Combine(int i)
        {
            (var a, var b) = (_spans[2 * i], _spans[(2 * i) + 1]);
            int group = a.Group == None ? b.Group
                : b.Group == None ? a.Group
                : a.Group != Mixed && b.Group != Mixed && Find(_parent, a.Group) == Find(_parent, b.Group) ? a.Group
                : Mixed;
            _spans[i] = (Math.Min(a.Top, b.Top), Math.Max(a.Bottom, b.Bottom), Math.Max(a.Right, b.Right), group);
        }
    }

    /// <summary>Lines by the height of their middles, to look only at those level with a box.</summary>
    private sealed class Heights
    {
        private readonly List<PageLine> _lines;
        private readonly int[] _order;
        private readonly double[] _middles;
        private readonly PageBox[] _boxes;

        public Heights(List<PageLine> lines)
        {
            _lines = lines;
            _boxes = [.. lines.Select(l => l.Box)];
            _order = [.. Enumerable.Range(0, lines.Count)];
            _middles = [.. _boxes.Select(b => b.CenterY)];
            Array.Sort(_middles, _order);
        }

        /// <summary>The box of the line at a place in height order.</summary>
        public PageBox this[int place] => _boxes[_order[place]];

        /// <summary>The places, from and up to, of the lines whose middles are between two heights.</summary>
        public (int From, int To) Between(double top, double bottom)
        {
            int from = First(top, false);
            return (from, Math.Max(from, First(bottom, true)));
        }

        /// <summary>The lines at those places, in the order the lines came.</summary>
        public IEnumerable<PageLine> InOrder(int from, int to)
        {
            int[] found = _order[from..to];
            Array.Sort(found);
            return found.Select(i => _lines[i]);
        }

        private int First(double height, bool after)
        {
            int low = 0, high = _middles.Length;
            while (low < high)
            {
                int middle = (low + high) / 2;
                (low, high) = _middles[middle] > height || (!after && _middles[middle] == height) ? (low, middle) : (middle + 1, high);
            }

            return low;
        }
    }

    private static int Find(int[] parent, int i)
    {
        while (parent[i] != i)
        {
            parent[i] = parent[parent[i]];
            i = parent[i];
        }

        return i;
    }
}
