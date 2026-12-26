using System.Numerics;

using Egami.Colors;
using Egami.Drawing;
using Egami.Pixels;

using Egap.Pdf.Images;

namespace Egap.Pdf.Rendering;

/// <summary>
/// The <c>sh</c> operator and shading patterns (8.7.4): a shading paints the whole clip with <c>sh</c>, or what a fill,
/// stroke or glyph covers as a pattern, mapped from shading space to the page by the pattern matrix and the space of the
/// content the pattern is used in. A pattern's background fills under it; <c>sh</c> ignores the background, as the spec says.
/// </summary>
internal sealed partial class PageRenderer
{
    /// <summary>The matrix of each content stream being walked: the page's start, then each form's, which patterns live in.</summary>
    private readonly Stack<PdfMatrix> patternSpaces = new();

    protected override void OnShading(PdfObject? shading, PdfName name)
    {
        if (shading is null)
        {
            Warn(PdfWarningCode.MalformedContent, $"The shading /{name.Value} is not in the resources.");
            return;
        }

        PdfGraphicsState state = State;
        if (Shading(shading) is not ShadingPaint ready || Begin(state, 0, state.Matrix) is not int restore)
        {
            return;
        }

        if (ready.BBox is PdfRectangle box)
        {
            canvas.ClipRect(new RectF((float)box.Left, (float)box.Bottom, (float)box.Width, (float)box.Height), ClipOp.Intersect, settings.AntialiasPaths);
        }

        if (ready.Paint is Paint paint)
        {
            canvas.DrawPaint(Shaded(paint, state.FillAlpha, Matrix3x2.Identity));
        }
        else
        {
            DrawMesh(ready, state.FillAlpha);
        }

        End(restore);
    }

    /// <summary>The paint a pattern colour stands for: a shading pattern's gradient now, tiling patterns with task 14.</summary>
    private Paint? PatternPaint(PdfColor color, double alpha, PdfMatrix drawing)
    {
        if (color.Pattern is not PdfName name || Resources?.Get<PdfDictionary>("Pattern")?.Get(name)?.Resolve() is not PdfObject pattern)
        {
            Warn(PdfWarningCode.MalformedContent, $"The pattern /{color.Pattern?.Value} is not in the resources.");
            return null;
        }

        PdfDictionary dictionary = pattern as PdfDictionary ?? (pattern as PdfStream)?.Dictionary ?? [];
        if (dictionary.GetInt("PatternType") != 2 || dictionary.Get("Shading")?.Resolve() is not PdfObject shading || Shading(shading) is not ShadingPaint ready)
        {
            return TilingPaint(pattern, color, alpha, drawing);
        }

        // Shading space to the current user space: the pattern matrix into the content's space, then back from the CTM.
        PdfMatrix space = (PdfMatrix.FromArray(dictionary.Get<PdfArray>("Matrix")) ?? PdfMatrix.Identity) * patternSpaces.Peek();
        if (!drawing.TryInvert(out PdfMatrix fromUser))
        {
            return null;
        }

        PdfMatrix local = space * fromUser;
        Matrix3x2 m = new((float)local.A, (float)local.B, (float)local.C, (float)local.D, (float)local.E, (float)local.F);
        if (!Finite(m))
        {
            Warn(PdfWarningCode.MalformedContent, $"The pattern /{color.Pattern?.Value} has a matrix out of range.");
            return null;
        }

        if ((ready.Paint is Paint gradient ? ready.BoxedPaint(gradient) : ready.MeshPaint()) is not Paint paint)
        {
            return null;
        }

        Paint shaded = Shaded(paint, alpha, m);
        if (ready.Background is RgbaF32 background && background.A > 0)
        {
            // The background fills the area the shading leaves (8.7.4.3). Both are one object: blended at full strength, then
            // painted at the alpha.
            shaded = new BlendPaint(new SolidPaint(background), shaded with { Opacity = 1, BlendMode = Egami.Operations.BlendMode.SourceOver }, Egami.Operations.BlendMode.SourceOver)
            {
                Opacity = (float)alpha,
                BlendMode = shaded.BlendMode,
                Antialias = shaded.Antialias,
            };
        }

        return shaded;
    }

    private Paint Shaded(Paint paint, double alpha, Matrix3x2 local)
    {
        return paint with
        {
            Opacity = (float)alpha,
            LocalMatrix = local,
            BlendMode = BlendModeOf(State.BlendMode),
            Antialias = settings.AntialiasPaths,
        };
    }

    /// <summary>A shading read once per document; null with a warning when it cannot be read.</summary>
    private ShadingPaint? Shading(PdfObject shading)
    {
        try
        {
            InkMap? inks = Inks;
            TransferTable? transfer = inks is null ? Transfer : null;
            PdfDictionary? dictionary = shading as PdfDictionary ?? (shading as PdfStream)?.Dictionary;
            RenderingIntent intent = ColorContext.IntentOf(State.RenderingIntent);
            ColorUse use = new(colors, intent, ColorUse.NamedSpace(dictionary?.Get("ColorSpace"), Resources));
            return cache.Shading(shading, use, inks, transfer, () => Shadings.Read(shading, colors, Resources, intent, inks, transfer));
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or PdfException and not PdfLimitException)
        {
            Warn(PdfWarningCode.MalformedContent, $"A shading could not be read: {e.Message}");
            return null;
        }
    }

    /// <summary>A mesh shading drawn with <c>sh</c>: its triangles and patches in the current user space.</summary>
    private void DrawMesh(ShadingPaint shading, double alpha, bool layered = false)
    {
        if (shading.Mesh is not MeshShading mesh)
        {
            return;
        }

        // A shading is one object whose later patches replace earlier ones: under an alpha or blend mode they are drawn
        // together in a layer, which takes both.
        Egami.Operations.BlendMode blend = BlendModeOf(State.BlendMode);
        bool together = !layered && (alpha < 1 || blend != Egami.Operations.BlendMode.SourceOver);
        int saved = together ? canvas.SaveLayer(new LayerOptions { Opacity = (float)alpha, BlendMode = blend }) : 0;
        mesh.Draw(canvas, new SolidPaint(new RgbaF32(1, 1, 1, 1)) { Antialias = settings.AntialiasPaths });
        if (together)
        {
            canvas.RestoreToCount(saved);
        }
    }
}
