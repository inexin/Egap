using System.Xml.Linq;

using Egami.Drawing;

using Egap.Documents.DrawingML;
using Egap.Presentations.Pptx;

namespace Egap.Presentations.Drawing;

/// <summary>Measuring a shape's text the way it is drawn, for fitting it to its shape.</summary>
internal sealed partial class SlideRenderer
{
    /// <summary>
    /// The font scales PowerPoint tries when text shrinks on overflow, in thousandths of a percent: 100 % down to 25 % in
    /// steps of 7.5 %, as it writes them in <c>a:normAutofit/@fontScale</c>.
    /// </summary>
    private static readonly int[] FontScales = [100_000, 92_500, 85_000, 77_500, 70_000, 62_500, 55_000, 47_500, 40_000, 32_500, 25_000];

    /// <summary>The line spacing cuts PowerPoint tries with each font scale (<c>a:normAutofit/@lnSpcReduction</c>).</summary>
    private static readonly int[] SpacingCuts = [0, 10_000, 20_000];

    /// <summary>
    /// The font scale and line spacing cut that fit <paramref name="shape"/>'s text in its shape, as PowerPoint finds them
    /// when the text shrinks on overflow: the first pair in its order whose text is no taller than the box, else the
    /// smallest. Null when the shape has no position or its text runs down the box.
    /// </summary>
    public static (int FontScale, int SpacingCut)? Shrink(SlideShape shape)
    {
        if (Measure(shape) is not { } measure)
        {
            return null;
        }

        (TextFrame frame, RectF rect) = measure;
        if (TextEngine.Height(frame, rect.Width) <= rect.Height + 0.01f)
        {
            return (100_000, 0);
        }

        foreach (int scale in FontScales)
        {
            foreach (int cut in SpacingCuts)
            {
                // PowerPoint cuts the line spacing only once the font has shrunk a step, and past that step keeps it cut all the way.
                if (scale == 100_000 || (scale < FontScales[1] && cut != SpacingCuts[^1]))
                {
                    continue;
                }

                if (TextEngine.Height(frame, rect.Width, scale / 100_000f, cut / 100_000f) <= rect.Height + 0.01f)
                {
                    return (scale, cut);
                }
            }
        }

        return (FontScales[^1], SpacingCuts[^1]);
    }

    /// <summary>How tall in EMUs <paramref name="shape"/> must be to hold its text at its width, as a shape that resizes to fit its text (<c>a:spAutoFit</c>) is; null as for <see cref="Shrink"/>.</summary>
    public static long? FittedHeight(SlideShape shape)
    {
        if (Measure(shape) is not { } measure)
        {
            return null;
        }

        (TextFrame frame, RectF rect) = measure;
        float need = TextEngine.Height(frame, rect.Width);

        // The text's box is the shape's less what its geometry keeps for itself; the shape grows by what the text needs more.
        float extra = need - rect.Height;
        // The height is the shape's own, in its group's units.
        double scale = GroupScale(shape.Element).Y;
        long height = (long)Math.Round((((shape.EffectiveTransform?.Height ?? 0) / (double)ShapeTransform.EmusPerPoint) + (extra / scale)) * ShapeTransform.EmusPerPoint);
        return Math.Max(0, height);
    }

    /// <summary>The shape's text frame, without autofit, and the box its text is set in, in points, the insets included.</summary>
    private static (TextFrame Frame, RectF Rect)? Measure(SlideShape shape)
    {
        if (shape is not AutoShape || shape.EffectiveTransform is not { } place || place.Width <= 0)
        {
            return null;
        }

        SlideRenderer renderer = new(shape.Owner, null!, new SlideRenderOptions());
        ShapeLook look = ShapeLook.Of(shape);
        if (look.TextBodies.Count == 0)
        {
            return null;
        }

        XElement spPr = look.Properties;
        ShapeGeometry geometry = ShapeGeometry.Read(spPr) ?? ShapeGeometry.Preset("rect")!;
        // Groups around the shape may scale it: the text is set in the box as it is drawn, at its own size.
        (double sx, double sy) = GroupScale(shape.Element);
        float width = (float)(place.WidthPoints * sx), height = (float)(place.HeightPoints * sy);
        RectF rect = geometry.Layout(width, height, spPr.Element(A + "prstGeom")?.Element(A + "avLst")).TextRect;
        TextFrame frame = new(look, renderer.MasterTextStyle(look), renderer.presentation.Main.Root.Element(P + "defaultTextStyle"), renderer.Theme, renderer.Fonts, renderer.Fields);
        string vert = frame.BodyAttribute("vert") ?? "horz";
        if (vert != "horz" || frame.Warp is not null)
        {
            return null;
        }

        return (frame, rect);
    }

    /// <summary>How much the groups around <paramref name="element"/> scale it, across and down, as they are drawn.</summary>
    private static (double X, double Y) GroupScale(XElement element)
    {
        double x = 1, y = 1;
        foreach (XElement group in element.Ancestors(P + "grpSp"))
        {
            XElement? xfrm = group.Element(P + "grpSpPr")?.Element(A + "xfrm");
            if (Offset(xfrm, "off", "ext") is { } box && Offset(xfrm, "chOff", "chExt") is { Width: > 0, Height: > 0 } child
                && box.Width > 0 && box.Height > 0)
            {
                x *= box.Width / child.Width;
                y *= box.Height / child.Height;
            }
        }

        return (x, y);
    }
}
