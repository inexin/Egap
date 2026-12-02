using Egami.Pixels;

using Egap.Pdf;

namespace Egap.Documents.Pdf;

/// <summary>What a painted path draws, judged from its segments.</summary>
internal enum SceneShapeKind
{
    /// <summary>Anything else: a polygon, a curve, several subpaths.</summary>
    Other = 0,

    /// <summary>An upright rectangle (<c>re</c>, or four lines along its edges).</summary>
    Rectangle = 1,

    /// <summary>An upright rectangle with rounded corners: straight edges joined by curves; <see cref="SceneShape.CornerRadius"/> says how round.</summary>
    RoundedRectangle = 2,

    /// <summary>An upright ellipse or circle drawn with curves.</summary>
    Ellipse = 3,

    /// <summary>One straight line, or a rectangle with no width or no height; <see cref="SceneShape.Start"/> and <see cref="SceneShape.End"/> are its ends.</summary>
    Line = 4,
}

/// <summary>What a painted path is for on the page, as far as the layout says.</summary>
internal enum SceneShapeRole
{
    /// <summary>A drawing of its own: a box, a divider, part of a figure.</summary>
    None = 0,

    /// <summary>A rule of a table the analysis found: a line, a thin bar or an outline inside the table.</summary>
    TableRule = 1,

    /// <summary>A filled rectangle inside a table the analysis found: the shading of a cell, row or column.</summary>
    CellFill = 2,

    /// <summary>A filled shape over (nearly) the whole page: the page's colour.</summary>
    Background = 3,

    /// <summary>A thin horizontal bar under or through a line of text: an underline or strikethrough.</summary>
    TextDecoration = 4,
}

/// <summary>
/// A painted path on the displayed page with what it is: its kind and role, its box, its fill and stroke in sRGB (null when
/// it is not filled or not stroked, or painted with a pattern), the stroke's width, and for a rounded rectangle its corner
/// radius and for a line its ends. <see cref="Path"/> holds the segments and the rest of what was read.
/// </summary>
internal sealed record SceneShape(PagePath Path, SceneShapeKind Kind, SceneShapeRole Role, Rgba8? Fill, Rgba8? Stroke, double CornerRadius, PdfPoint Start, PdfPoint End)
{
    /// <summary>The path's bounds on the displayed page, without the stroke's width.</summary>
    public PageBox Bounds => Path.Bounds;

    /// <summary>The stroke's width in points; meaningful when <see cref="Stroke"/> is set.</summary>
    public double LineWidth => Path.LineWidth;

    /// <summary>Whether the path is filled.</summary>
    public bool Filled => Path.Filled;

    /// <summary>Whether the path is stroked.</summary>
    public bool Stroked => Path.Stroked;

    /// <summary>Whether the path is marked as an artifact (page furniture).</summary>
    public bool IsArtifact => Path.IsArtifact;

    /// <summary>
    /// A painted bar no more than 2.5 points high and at least 2 wide: what could be an underline, a strikethrough or a
    /// horizontal rule.
    /// </summary>
    public bool IsHorizontalBar => IsBar(Path);

    /// <summary>Whether a path is a <see cref="IsHorizontalBar"/>, without classifying it.</summary>
    public static bool IsBar(PagePath path)
    {
        return path.Bounds.Height <= 2.5 && path.Bounds.Width >= 2 && (path.Filled || path.Stroked);
    }

    public override string ToString()
    {
        return $"{Kind} {Role} ({Bounds.Left:0.#}, {Bounds.Top:0.#}, {Bounds.Right:0.#}, {Bounds.Bottom:0.#})";
    }
}

/// <summary>Classifies a page's paths into <see cref="SceneShape"/>s: their kind from the segments, their role from the page's layout.</summary>
internal static class SceneShapes
{
    /// <summary>How far, in points, a point may sit from where a shape needs it.</summary>
    private const double Tolerance = 0.5;

    /// <summary>How far, in points, a table's rules and fills may reach outside its box.</summary>
    private const double TableMargin = 2;

    /// <summary>The share of the page a filled shape must cover to be the page's background.</summary>
    private const double BackgroundShare = 0.9;

    public static List<SceneShape> Classify(PageScene scene)
    {
        IReadOnlyList<PagePath> paths = scene.Content.Paths;
        List<SceneShape> shapes = new(paths.Count);
        if (paths.Count == 0)
        {
            return shapes;
        }

        List<PageBox> tables = [];
        foreach (TableDraft table in scene.Tables)
        {
            AddTables(table, tables);
        }

        double pageArea = scene.Width * scene.Height;
        foreach (PagePath path in paths)
        {
            (SceneShapeKind kind, double radius, PdfPoint start, PdfPoint end) = Kind(path);
            SceneShapeRole role = Role(path, kind, tables, scene, pageArea);
            shapes.Add(new SceneShape(path, kind, role, path.Filled ? Color(path.FillColor) : null, path.Stroked ? Color(path.StrokeColor) : null, radius, start, end));
        }

        return shapes;
    }

    private static void AddTables(TableDraft table, List<PageBox> boxes)
    {
        if (!table.Box.IsEmpty)
        {
            boxes.Add(table.Box);
        }

        foreach (CellDraft cell in table.Cells)
        {
            foreach (TableDraft nested in cell.Tables)
            {
                AddTables(nested, boxes);
            }
        }
    }

    private static Rgba8? Color(PdfColor color)
    {
        return color.Pattern is null ? ModelColors.Exact(color) : null;
    }

    private static SceneShapeRole Role(PagePath path, SceneShapeKind kind, List<PageBox> tables, PageScene scene, double pageArea)
    {
        PageBox b = path.Bounds;
        if (path.Filled && pageArea > 0 && b.Intersect(scene.Bounds).Area >= pageArea * BackgroundShare)
        {
            return SceneShapeRole.Background;
        }

        bool thin = Math.Min(b.Width, b.Height) <= 2.5;
        foreach (PageBox table in tables)
        {
            if (!Within(b, table))
            {
                continue;
            }

            if (kind == SceneShapeKind.Rectangle && path.Filled && !thin)
            {
                return SceneShapeRole.CellFill;
            }

            if (kind is SceneShapeKind.Line or SceneShapeKind.Rectangle || (thin && path.Filled) || Straight(path))
            {
                return SceneShapeRole.TableRule;
            }
        }

        if (b.Height <= 2.5 && b.Width >= 2 && b.Width > b.Height * 2 && (path.Filled || path.Stroked))
        {
            foreach (PageLine line in scene.Content.Lines)
            {
                PageBox l = line.Box;
                double overlap = Math.Min(l.Right, b.Right) - Math.Max(l.Left, b.Left);
                if (line.IsHorizontal && overlap >= b.Width * 0.5 && b.CenterY >= l.Top + l.Height * 0.25 && b.CenterY <= l.Bottom + 3)
                {
                    return SceneShapeRole.TextDecoration;
                }
            }
        }

        return SceneShapeRole.None;
    }

    private static bool Within(PageBox inner, PageBox outer)
    {
        return inner.Left >= outer.Left - TableMargin && inner.Right <= outer.Right + TableMargin && inner.Top >= outer.Top - TableMargin
            && inner.Bottom <= outer.Bottom + TableMargin;
    }

    /// <summary>Whether a path is made only of upright and level straight lines: a grid of rules drawn as one path.</summary>
    private static bool Straight(PagePath path)
    {
        PdfPoint current = default;
        foreach (PdfPathSegment segment in path.Segments)
        {
            switch (segment.Verb)
            {
                case PdfPathVerb.CurveTo:
                    return false;
                case PdfPathVerb.LineTo when Math.Abs(segment.Point.X - current.X) > Tolerance && Math.Abs(segment.Point.Y - current.Y) > Tolerance:
                    return false;
            }

            current = segment.Point;
        }

        return true;
    }

    /// <summary>The kind of shape a path draws, with a rounded rectangle's corner radius and a line's ends.</summary>
    internal static (SceneShapeKind Kind, double Radius, PdfPoint Start, PdfPoint End) Kind(PagePath path)
    {
        IReadOnlyList<PdfPathSegment> segments = path.Segments;
        PageBox b = path.Bounds;
        if (segments.Count < 2 || segments[0].Verb != PdfPathVerb.MoveTo || b.IsEmpty)
        {
            return (SceneShapeKind.Other, 0, default, default);
        }

        int lines = 0, curves = 0;
        for (int i = 1; i < segments.Count; i++)
        {
            switch (segments[i].Verb)
            {
                case PdfPathVerb.MoveTo:
                    // A second subpath: a shape of several parts, unless it is an empty move at the end.
                    if (i < segments.Count - 1)
                    {
                        return (SceneShapeKind.Other, 0, default, default);
                    }

                    break;
                case PdfPathVerb.LineTo:
                    lines++;
                    break;
                case PdfPathVerb.CurveTo:
                    curves++;
                    break;
            }
        }

        if (curves == 0)
        {
            if (lines == 1)
            {
                return (SceneShapeKind.Line, 0, segments[0].Point, segments.First(s => s.Verb == PdfPathVerb.LineTo).Point);
            }

            if (Box(segments, b))
            {
                // A rectangle with no height or no width is a line along it.
                if (b.Height < 0.01 || b.Width < 0.01)
                {
                    return (SceneShapeKind.Line, 0, new PdfPoint(b.Left, b.Top), new PdfPoint(b.Right, b.Bottom));
                }

                return (SceneShapeKind.Rectangle, 0, default, default);
            }

            return (SceneShapeKind.Other, 0, default, default);
        }

        if (curves >= 4 && Ellipse(segments, b))
        {
            return (SceneShapeKind.Ellipse, 0, default, default);
        }

        if (curves >= 4 && Rounded(segments, b) is double radius)
        {
            return (SceneShapeKind.RoundedRectangle, radius, default, default);
        }

        return (SceneShapeKind.Other, 0, default, default);
    }

    /// <summary>Four or five points (the last back at the first), each at a corner of the bounds.</summary>
    private static bool Box(IReadOnlyList<PdfPathSegment> segments, PageBox b)
    {
        int points = 0;
        foreach (PdfPathSegment segment in segments)
        {
            if (segment.Verb is PdfPathVerb.MoveTo or PdfPathVerb.LineTo)
            {
                points++;
                if (!Corner(segment.Point, b))
                {
                    return false;
                }
            }
        }

        return points is 4 or 5;
    }

    private static bool Corner(PdfPoint p, PageBox b)
    {
        return (Math.Abs(p.X - b.Left) < Tolerance || Math.Abs(p.X - b.Right) < Tolerance) && (Math.Abs(p.Y - b.Top) < Tolerance || Math.Abs(p.Y - b.Bottom) < Tolerance);
    }

    /// <summary>Only curves, whose ends and middles all lie on the ellipse that fills the bounds (within 3 %).</summary>
    private static bool Ellipse(IReadOnlyList<PdfPathSegment> segments, PageBox b)
    {
        double rx = b.Width / 2, ry = b.Height / 2;
        if (rx < 0.5 || ry < 0.5)
        {
            return false;
        }

        PdfPoint current = segments[0].Point;
        if (!OnEllipse(current, b, rx, ry))
        {
            return false;
        }

        for (int i = 1; i < segments.Count; i++)
        {
            PdfPathSegment s = segments[i];
            switch (s.Verb)
            {
                case PdfPathVerb.CurveTo:
                    // The curve at t = 1/2.
                    PdfPoint middle = new((current.X + (3 * s.Control1.X) + (3 * s.Control2.X) + s.Point.X) / 8,
                        (current.Y + (3 * s.Control1.Y) + (3 * s.Control2.Y) + s.Point.Y) / 8);
                    if (!OnEllipse(s.Point, b, rx, ry) || !OnEllipse(middle, b, rx, ry))
                    {
                        return false;
                    }

                    break;
                case PdfPathVerb.LineTo when Math.Abs(s.Point.X - current.X) > Tolerance || Math.Abs(s.Point.Y - current.Y) > Tolerance:
                    return false;
            }

            current = s.Point;
        }

        return true;
    }

    private static bool OnEllipse(PdfPoint p, PageBox b, double rx, double ry)
    {
        double x = (p.X - b.CenterX) / rx, y = (p.Y - b.CenterY) / ry;
        return Math.Abs(Math.Sqrt((x * x) + (y * y)) - 1) <= 0.03;
    }

    /// <summary>
    /// Straight edges along the bounds joined by curves in the corners: the corner radius (the furthest a curve's end is from
    /// its corner), or null when the path is not that.
    /// </summary>
    private static double? Rounded(IReadOnlyList<PdfPathSegment> segments, PageBox b)
    {
        double radius = 0;
        PdfPoint current = segments[0].Point;
        if (!OnEdge(current, b))
        {
            return null;
        }

        for (int i = 1; i < segments.Count; i++)
        {
            PdfPathSegment s = segments[i];
            switch (s.Verb)
            {
                case PdfPathVerb.LineTo:
                    bool level = Math.Abs(s.Point.Y - current.Y) < Tolerance, upright = Math.Abs(s.Point.X - current.X) < Tolerance;
                    if (!(level || upright) || !OnEdge(s.Point, b))
                    {
                        return null;
                    }

                    break;
                case PdfPathVerb.CurveTo:
                    radius = Math.Max(radius, Math.Max(FromCorner(current, b), FromCorner(s.Point, b)));
                    break;
            }

            current = s.Point;
        }

        // Rounding of more than half the shorter side is not a rounded rectangle.
        return radius > 0 && radius <= (Math.Min(b.Width, b.Height) / 2) + Tolerance ? radius : null;
    }

    private static bool OnEdge(PdfPoint p, PageBox b)
    {
        return Math.Abs(p.X - b.Left) < Tolerance || Math.Abs(p.X - b.Right) < Tolerance || Math.Abs(p.Y - b.Top) < Tolerance || Math.Abs(p.Y - b.Bottom) < Tolerance;
    }

    /// <summary>How far along the edges a point is from its nearest corner.</summary>
    private static double FromCorner(PdfPoint p, PageBox b)
    {
        double dx = Math.Min(Math.Abs(p.X - b.Left), Math.Abs(p.X - b.Right));
        double dy = Math.Min(Math.Abs(p.Y - b.Top), Math.Abs(p.Y - b.Bottom));
        return Math.Max(dx, dy);
    }
}
