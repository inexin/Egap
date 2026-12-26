using Egami.Pixels;

using Egap.Pdf;

namespace Egap.Documents.Pdf;

/// <summary>How a rule is drawn along its length.</summary>
internal enum SceneDash
{
    /// <summary>One unbroken line.</summary>
    Solid = 0,

    /// <summary>Dashes longer than the line is wide.</summary>
    Dashed = 1,

    /// <summary>Dots: dashes no longer than about twice the line's width.</summary>
    Dotted = 2,
}

/// <summary>
/// A straight level or upright line drawn on the page, as a ruling line of a table or a form: whether it is level, where it
/// stands across (<see cref="At"/>: its y when level, its x when upright), where it runs from and to along its length, its
/// width in points, colour and dash. Strokes, thin filled bars, the edges of stroked rectangles and the straight pieces of a
/// grid drawn as one path all become rules.
/// </summary>
internal readonly record struct SceneRule(bool Horizontal, double At, double From, double To, double Width, Rgba8 Color, SceneDash Dash)
{
    /// <summary>The thickest a bar may be and still be a rule rather than a filled box.</summary>
    internal const double MaxBar = 2.5;

    /// <summary>The rule's length.</summary>
    public double Length => To - From;

    /// <summary>
    /// The rules of a page's shapes: table rules and the level and upright lines and bars drawn outside tables; not text
    /// decorations, the page's background or curves.
    /// </summary>
    public static List<SceneRule> Of(IReadOnlyList<SceneShape> shapes)
    {
        // Most shapes give one rule, a rectangle four.
        List<SceneRule> rules = new(shapes.Count + 16);
        foreach (SceneShape shape in shapes)
        {
            if (shape.Role is SceneShapeRole.TextDecoration or SceneShapeRole.Background || (shape.Role == SceneShapeRole.CellFill && !shape.Stroked))
            {
                continue;
            }

            Add(shape, rules);
        }

        return rules;
    }

    private static void Add(SceneShape shape, List<SceneRule> rules)
    {
        PageBox b = shape.Bounds;
        if (shape.Filled && shape.Fill is Rgba8 fill && !shape.Stroked && shape.Kind is SceneShapeKind.Rectangle or SceneShapeKind.Line)
        {
            // A thin filled bar is a rule as thick as the bar.
            if (b.Height <= MaxBar && b.Width > b.Height * 2)
            {
                rules.Add(new SceneRule(true, b.CenterY, b.Left, b.Right, Math.Max(b.Height, 0.1), fill, SceneDash.Solid));
            }
            else if (b.Width <= MaxBar && b.Height > b.Width * 2)
            {
                rules.Add(new SceneRule(false, b.CenterX, b.Top, b.Bottom, Math.Max(b.Width, 0.1), fill, SceneDash.Solid));
            }

            return;
        }

        if (shape.Filled && shape.Fill is Rgba8 ink && !shape.Stroked && shape.Kind == SceneShapeKind.Other)
        {
            // Thin bars filled in one path, as a grid is often written.
            foreach (PageBox bar in RuledTables.Bars(shape.Path))
            {
                bool level = bar.Width > bar.Height;
                rules.Add(level
                    ? new SceneRule(true, bar.CenterY, bar.Left, bar.Right, Math.Max(bar.Height, 0.1), ink, SceneDash.Solid)
                    : new SceneRule(false, bar.CenterX, bar.Top, bar.Bottom, Math.Max(bar.Width, 0.1), ink, SceneDash.Solid));
            }

            return;
        }

        if (!shape.Stroked || shape.Stroke is not Rgba8 stroke)
        {
            return;
        }

        double width = Math.Max(shape.LineWidth, 0.1);
        SceneDash dash = DashOf(shape.Path.Dash, width);
        if (shape.Kind == SceneShapeKind.Rectangle)
        {
            rules.Add(new SceneRule(true, b.Top, b.Left, b.Right, width, stroke, dash));
            rules.Add(new SceneRule(true, b.Bottom, b.Left, b.Right, width, stroke, dash));
            rules.Add(new SceneRule(false, b.Left, b.Top, b.Bottom, width, stroke, dash));
            rules.Add(new SceneRule(false, b.Right, b.Top, b.Bottom, width, stroke, dash));
            return;
        }

        // Lines, and the level and upright pieces of any other straight path: a grid drawn as one path.
        PdfPoint start = default, current = default;
        foreach (PdfPathSegment segment in shape.Path.Segments)
        {
            switch (segment.Verb)
            {
                case PdfPathVerb.MoveTo:
                    start = current = segment.Point;
                    continue;
                case PdfPathVerb.LineTo:
                    Line(current, segment.Point, width, stroke, dash, rules);
                    break;
                case PdfPathVerb.Close:
                    Line(current, start, width, stroke, dash, rules);
                    current = start;
                    continue;
            }

            current = segment.Point;
        }
    }

    private static void Line(PdfPoint a, PdfPoint b, double width, Rgba8 color, SceneDash dash, List<SceneRule> rules)
    {
        double dx = Math.Abs(b.X - a.X), dy = Math.Abs(b.Y - a.Y);
        if (dy <= 0.5 && dx >= 1)
        {
            rules.Add(new SceneRule(true, (a.Y + b.Y) / 2, Math.Min(a.X, b.X), Math.Max(a.X, b.X), width, color, dash));
        }
        else if (dx <= 0.5 && dy >= 1)
        {
            rules.Add(new SceneRule(false, (a.X + b.X) / 2, Math.Min(a.Y, b.Y), Math.Max(a.Y, b.Y), width, color, dash));
        }
    }

    /// <summary>Solid for no dashes, dotted when the dashes are no longer than twice the width, dashed otherwise.</summary>
    internal static SceneDash DashOf(IReadOnlyList<double> lengths, double width)
    {
        if (lengths.Count == 0 || lengths.All(l => l <= 0))
        {
            return SceneDash.Solid;
        }

        double on = lengths[0];
        return on <= Math.Max(width * 2, 1.5) ? SceneDash.Dotted : SceneDash.Dashed;
    }
}
