using System.Globalization;
using System.Numerics;

using Egami;
using Egami.Drawing;
using Egami.Operations;
using Egami.Pixels;

using DrawingPath = Egami.Drawing.Path;

namespace Egap.Pdf;

/// <summary>
/// An Egami canvas that draws onto a PDF page: the same drawing code that fills a raster writes PDF operators here (Phase 3,
/// hub Q10). Paths, strokes, clips, opacity and blend modes become vector content; what PDF cannot express is drawn into an
/// image at <see cref="PdfCanvasOptions.FallbackDpi"/> and placed instead, with a warning.
/// </summary>
/// <remarks>
/// <para>
/// By default the canvas is in points, y down, from the top left of the page's crop box with the page's <c>/Rotate</c> applied,
/// so it draws what a viewer shows; <see cref="PdfCanvasCoordinates.Pdf"/> draws in PDF's own space instead. The drawing goes
/// over or under the page's existing content without touching it (Phase 3 design Q5), and is written when the canvas is
/// disposed.
/// </para>
/// <para>
/// PDF can only multiply the current transformation matrix, so a canvas transform is written lazily: drawing calls that share
/// a transform are written together inside <c>q</c>, the transform's <c>cm</c> and <c>Q</c>. Clips are written in device
/// space at the level of their <see cref="Canvas.Save"/>, so <see cref="Canvas.Restore"/> undoes them as PDF's <c>Q</c> does.
/// </para>
/// </remarks>
public sealed partial class PdfCanvas : Canvas
{
    private static readonly Dictionary<BlendMode, string> PdfBlendModes = new()
    {
        [BlendMode.SourceOver] = "Normal",
        [BlendMode.Multiply] = "Multiply",
        [BlendMode.Screen] = "Screen",
        [BlendMode.Overlay] = "Overlay",
        [BlendMode.Darken] = "Darken",
        [BlendMode.Lighten] = "Lighten",
        [BlendMode.ColorDodge] = "ColorDodge",
        [BlendMode.ColorBurn] = "ColorBurn",
        [BlendMode.HardLight] = "HardLight",
        [BlendMode.SoftLight] = "SoftLight",
        [BlendMode.Difference] = "Difference",
        [BlendMode.Exclusion] = "Exclusion",
        [BlendMode.Hue] = "Hue",
        [BlendMode.Saturation] = "Saturation",
        [BlendMode.Color] = "Color",
        [BlendMode.Luminosity] = "Luminosity",
    };

    private PdfContentWriter content = new();
    private readonly List<(PdfWarning Warning, int Count)> warnings = [];
    private readonly Dictionary<PdfWarning, int> warningIndex = [];
    private readonly PdfCanvasOptions options;
    private readonly PdfMatrix baseMatrix;
    private GraphicsGroup? group;
    private bool written;

    /// <summary>Whether the canvas draws a form XObject's content (an appearance stream) rather than a page's.</summary>
    private bool formTarget;

    /// <summary>
    /// The bounds of the current clip when a canvas in PDF coordinates has a crop box that reaches left of or below the origin:
    /// the base canvas's clip starts at (0, 0) and leaves that part out. <see langword="null"/> otherwise.
    /// </summary>
    private RectF? pdfClip;
    private readonly Stack<RectF>? pdfClips;

    /// <summary>The bounds of what can still be drawn, in device coordinates.</summary>
    private RectF ClipArea => pdfClip ?? DeviceClipBounds;

    /// <summary>How many of the canvas's units make an inch: 72, or a page writer's resolution.</summary>
    private float UnitsPerInch { get; init; } = 72;

    /// <summary>Starts drawing on a page.</summary>
    /// <param name="page">The page; its existing content is kept.</param>
    /// <param name="options">How to draw; <see cref="PdfCanvasOptions.Default"/> when <see langword="null"/>.</param>
    public PdfCanvas(PdfPage page, PdfCanvasOptions? options = null)
        : this(page, options ?? PdfCanvasOptions.Default, Layout(page ?? throw new ArgumentNullException(nameof(page)), options ?? PdfCanvasOptions.Default))
    {
        PdfRectangle crop = page.CropBox;
        if (this.options.Coordinates == PdfCanvasCoordinates.Pdf && (crop.Left < 0 || crop.Bottom < 0))
        {
            pdfClip = new RectF((float)crop.Left, (float)crop.Bottom, (float)crop.Width, (float)crop.Height);
            pdfClips = new Stack<RectF>();
        }
    }

    private PdfCanvas(PdfPage page, PdfCanvasOptions options, (float Width, float Height, PdfMatrix Base) layout)
        : base(layout.Width, layout.Height)
    {
        Page = page;
        this.options = options;
        baseMatrix = layout.Base;
        content.Save();
        if (!baseMatrix.IsIdentity)
        {
            content.Transform(baseMatrix);
        }
    }

    /// <summary>The page the canvas draws on.</summary>
    public PdfPage Page { get; }

    /// <summary>
    /// Gets the options the canvas's document is being optimized with as it is drawn
    /// (<see cref="PdfDocument.OptimizeAsDrawn"/>), or null. A drawer can check it to hand the canvas only the part of a
    /// picture it shows, so a cropped-away part is cut out of the samples.
    /// </summary>
    public PdfOptimizeOptions? OptimizingAsDrawn => Page.Document.OptimizingAsDrawn;

    /// <summary>
    /// A canvas that draws the content of a form XObject <paramref name="width"/> by <paramref name="height"/> points, such as
    /// a signature's appearance (Phase 5 task 6): y down from the top left, as on a page. It draws on a page that is in no
    /// page tree; once disposed, <see cref="FormContent"/> and <see cref="FormResources"/> are the form's stream and resources.
    /// </summary>
    internal static PdfCanvas ForForm(PdfDocument document, float width, float height)
    {
        PdfDictionary dictionary = new()
        {
            ["Type"] = PdfName.Get("Page"),
            ["MediaBox"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfReal(width), new PdfReal(height) },
            ["Resources"] = new PdfDictionary(),
        };
        PdfPage scratch = new(dictionary, null, document);
        return new PdfCanvas(scratch, PdfCanvasOptions.Default, Layout(scratch, PdfCanvasOptions.Default)) { formTarget = true };
    }

    /// <summary>
    /// A canvas for a page writer: as a default canvas, but in units of 1/<paramref name="resolution"/> inch, so a page writer's
    /// client draws in its device units with an identity transform.
    /// </summary>
    internal static PdfCanvas ForPageWriter(PdfPage page, PdfCanvasOptions? options, float resolution)
    {
        options ??= PdfCanvasOptions.Default;
        (float width, float height, PdfMatrix pageBase) = Layout(page, options);
        if (resolution == 72)
        {
            return new PdfCanvas(page, options, (width, height, pageBase));
        }

        double toPoints = 72.0 / resolution;
        return new PdfCanvas(page, options, ((float)(width / toPoints), (float)(height / toPoints), PdfMatrix.Scale(toPoints, toPoints) * pageBase)) { UnitsPerInch = resolution };
    }

    /// <summary>The matrix from a default canvas's space (points, y down from the displayed page's top left) to the page's user space.</summary>
    internal static PdfMatrix LayoutMatrix(PdfPage page)
    {
        return Layout(page, PdfCanvasOptions.Default).Base;
    }

    /// <summary>For a form canvas, the content written when it was disposed.</summary>
    internal byte[]? FormContent { get; private set; }

    /// <summary>For a form canvas, the resources the content uses.</summary>
    internal PdfDictionary FormResources => Page.Dictionary.Get<PdfDictionary>("Resources") ?? [];

    /// <summary>
    /// The transformation from the canvas's device space to the page's default user space: the flip and turn that make the
    /// canvas match the displayed page, or the identity for <see cref="PdfCanvasCoordinates.Pdf"/>.
    /// </summary>
    public PdfMatrix PageMatrix => baseMatrix;

    /// <summary>
    /// What was drawn as an image because PDF cannot express it, and anything else worth knowing: each warning once, in the
    /// order first met, with how many times it happened when more than once.
    /// </summary>
    public IReadOnlyList<PdfWarning> Warnings => [.. warnings.Select(w => w.Count == 1 ? w.Warning : w.Warning with { Message = string.Create(CultureInfo.InvariantCulture, $"{w.Warning.Message} ({w.Count} times)") })];

    /// <inheritdoc/>
    protected override void OnSave()
    {
        if (recorder is not null)
        {
            recorder.Save();
            return;
        }

        CloseGroup();
        content.Save();
        SavePdfClip();
    }

    /// <inheritdoc/>
    protected override void OnRestore()
    {
        if (recorder is not null)
        {
            recorder.Restore();
            return;
        }

        CloseGroup();
        content.Restore();
        RestorePdfClip();
    }

    private void SavePdfClip()
    {
        if (pdfClip is RectF clip)
        {
            pdfClips!.Push(clip);
        }
    }

    private void RestorePdfClip()
    {
        if (pdfClips is { Count: > 0 } clips)
        {
            pdfClip = clips.Pop();
        }
    }

    /// <summary>Keeps <see cref="pdfClip"/> to what a clip leaves, given the bounds of an intersecting clip in device coordinates.</summary>
    private void NarrowPdfClip(RectF bounds)
    {
        if (pdfClip is RectF clip)
        {
            pdfClip = clip.Intersect(bounds);
        }
    }

    /// <inheritdoc/>
    protected override void OnDrawPaint(Paint paint)
    {
        if (pdfClip is not RectF area)
        {
            base.OnDrawPaint(paint);
        }
        else if (!area.IsEmpty && Matrix3x2.Invert(Matrix, out Matrix3x2 inverse))
        {
            OnDrawPath(DrawingPath.Rect(area).Transform(inverse), null, paint);
        }
    }

    /// <inheritdoc/>
    protected override void OnSetMatrix(Matrix3x2 matrix)
    {
        // Written lazily, with the next drawing call that needs it.
        recorder?.SetMatrix(matrix);
    }

    /// <inheritdoc/>
    protected override void OnClipRect(RectF rect, ClipOp op, bool antialias)
    {
        if (recorder is not null)
        {
            recorder.ClipRect(rect, op, antialias);
            return;
        }

        if (op == ClipOp.Intersect && Matrix.M12 == 0 && Matrix.M21 == 0)
        {
            CloseGroup();
            Vector2 a = Vector2.Transform(new Vector2(rect.Left, rect.Top), Matrix);
            Vector2 b = Vector2.Transform(new Vector2(rect.Right, rect.Bottom), Matrix);
            content.Rectangle(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y)).Clip().EndPath();
            if (pdfClip is not null)
            {
                NarrowPdfClip(RectF.FromPoints([a, b]));
            }

            return;
        }

        OnClipPath(DrawingPath.Rect(rect), op, antialias);
    }

    /// <inheritdoc/>
    protected override void OnClipPath(DrawingPath path, ClipOp op, bool antialias)
    {
        if (recorder is not null)
        {
            recorder.ClipPath(path, op, antialias);
            return;
        }

        CloseGroup();
        DrawingPath device = path.Transform(Matrix);
        if (op == ClipOp.Difference)
        {
            // PDF clips only to the inside of a path: the outside is the bounds that could still be drawn, less the path.
            device = DrawingPath.Rect(ClipArea).Op(device, PathOp.Difference);
        }
        else if (pdfClip is not null)
        {
            NarrowPdfClip(device.IsEmpty ? RectF.Empty : device.Bounds);
        }

        if (device.IsEmpty)
        {
            content.Rectangle(0, 0, 0, 0).Clip().EndPath();
            return;
        }

        WritePath(device);
        content.Clip(device.FillRule == FillRule.EvenOdd).EndPath();
    }

    /// <inheritdoc/>
    protected override void OnDrawRect(RectF rect, Stroke? stroke, Paint paint)
    {
        if (recorder is not null)
        {
            Draw(recorder, rect, stroke, paint);
            return;
        }

        if (FillsStroke(paint, stroke))
        {
            OnDrawPath(DrawingPath.Rect(rect), stroke, paint);
            return;
        }

        if (!Begin(paint, stroke))
        {
            UnsupportedRect(rect, stroke, paint);
            return;
        }

        content.Rectangle(rect.X, rect.Y, rect.Width, rect.Height);
        Finish(stroke, FillRule.NonZero);
    }

    /// <inheritdoc/>
    protected override void OnDrawPath(DrawingPath path, Stroke? stroke, Paint paint)
    {
        if (recorder is not null)
        {
            Draw(recorder, path, stroke, paint);
            return;
        }

        if (FillsStroke(paint, stroke))
        {
            // Filled as its outline, cut finely enough for a closer look than the canvas's own scale.
            float scale = MathF.Max(1, MathF.Sqrt(MathF.Abs(Matrix.GetDeterminant()))) * 4;
            path = stroke!.ToPath(path, scale);
            stroke = null;
            if (path.IsEmpty)
            {
                return;
            }
        }

        if (!Begin(paint, stroke))
        {
            UnsupportedPath(path, stroke, paint);
            return;
        }

        WritePath(path);
        Finish(stroke, path.FillRule);
    }

    /// <inheritdoc/>
    protected override void OnDrawImage(Raster image, RectF source, RectF destination, SamplingOptions sampling, Paint? paint)
    {
        if (recorder is not null)
        {
            Raster kept = image.As<RgbaF32>();
            if (ReferenceEquals(kept, image))
            {
                kept = ((Raster<RgbaF32>)image).Copy();
            }

            recordedImages.Add(kept);
            recorder.DrawImage(kept, source, destination, sampling, paint);
            return;
        }

        DrawRaster(image, source, destination, sampling, paint);
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !written)
        {
            written = true;
            CloseGroup();
            content.Restore();
            if (formTarget)
            {
                FormContent = content.ToArray();
            }
            else
            {
                Page.AddContent(content.ToArray(), options.Placement);
            }

            content.Release();
        }

        base.Dispose(disposing);
    }

    /// <summary>The canvas's size and the matrix from it to the page's user space (Phase 3 design Q13).</summary>
    private static (float Width, float Height, PdfMatrix Base) Layout(PdfPage page, PdfCanvasOptions options)
    {
        PdfRectangle crop = page.CropBox;
        if (options.Coordinates == PdfCanvasCoordinates.Pdf)
        {
            return ((float)Math.Max(crop.Right, 1), (float)Math.Max(crop.Top, 1), PdfMatrix.Identity);
        }

        float width = (float)crop.Width, height = (float)crop.Height;
        return page.Rotate switch
        {
            90 => (height, width, new PdfMatrix(0, 1, 1, 0, crop.Left, crop.Bottom)),
            180 => (width, height, new PdfMatrix(-1, 0, 0, 1, crop.Right, crop.Bottom)),
            270 => (height, width, new PdfMatrix(0, -1, -1, 0, crop.Right, crop.Top)),
            _ => (width, height, new PdfMatrix(1, 0, 0, -1, crop.Left, crop.Top)),
        };
    }

    /// <summary>
    /// Opens the group for the current transform, then sets the paint and pen; <see langword="false"/> when PDF cannot
    /// express the paint and the call must fall back.
    /// </summary>
    private bool Begin(Paint paint, Stroke? stroke)
    {
        if (paint.Blur is not null || !PdfBlendModes.ContainsKey(paint.BlendMode) && !(paint.BlendMode == BlendMode.Source && Opaque(paint)))
        {
            return false;
        }

        if (paint is not SolidPaint solid)
        {
            return BeginShaded(paint, stroke);
        }

        GraphicsGroup g = OpenGroup();
        bool isStroke = stroke is not null;
        RgbaF32 color = solid.Color;
        (double r, double gr, double b) = (Math.Clamp(color.R, 0, 1), Math.Clamp(color.G, 0, 1), Math.Clamp(color.B, 0, 1));
        if (Ink is { } ink)
        {
            WriteInk(ink, isStroke);
            if (isStroke)
            {
                g.Stroke = null;
            }
            else
            {
                g.Fill = null;
            }
        }
        else if (isStroke ? g.Stroke != (r, gr, b) : g.Fill != (r, gr, b))
        {
            content.Rgb(r, gr, b, isStroke);
            if (isStroke)
            {
                g.Stroke = (r, gr, b);
            }
            else
            {
                g.Fill = (r, gr, b);
            }
        }

        SetAlpha(g, Math.Clamp(color.A, 0, 1) * paint.Opacity, paint.BlendMode);
        if (stroke is not null)
        {
            SetStroke(g, stroke);
        }

        return true;
    }

    private static bool Opaque(Paint paint)
    {
        return paint is SolidPaint solid && solid.Color.A >= 1 && paint.Opacity >= 1;
    }

    /// <summary>Sets the constant alpha and blend mode through a graphics state dictionary, shared by the whole document.</summary>
    private void SetAlpha(GraphicsGroup g, double alpha, BlendMode blend)
    {
        string mode = PdfBlendModes.TryGetValue(blend, out string? name) ? name : "Normal";
        double rounded = Math.Round(alpha, 4);
        if (g.Alpha == rounded && g.Blend == mode)
        {
            return;
        }

        SetAlphaState(g, rounded, mode);
    }

    private void SetAlphaState(GraphicsGroup g, double rounded, string mode)
    {
        PdfReference state = Page.Document.WrittenResources.ForValue(("ExtGState", rounded, mode), () => Page.Document.Objects.Add(new PdfDictionary
        {
            ["Type"] = PdfName.Get("ExtGState"),
            ["CA"] = new PdfReal(rounded),
            ["ca"] = new PdfReal(rounded),
            ["BM"] = PdfName.Get(mode),
        }));
        content.GraphicsState(AddResource("ExtGState", state));
        g.Alpha = rounded;
        g.Blend = mode;
    }

    private void SetStroke(GraphicsGroup g, Stroke stroke)
    {
        if (g.LineWidth != stroke.Width)
        {
            content.LineWidth(stroke.Width);
            g.LineWidth = stroke.Width;
        }

        if (g.Cap != (int)stroke.Cap)
        {
            content.LineCap((int)stroke.Cap);
            g.Cap = (int)stroke.Cap;
        }

        if (g.Join != (int)stroke.Join)
        {
            content.LineJoin((int)stroke.Join);
            g.Join = (int)stroke.Join;
        }

        if (stroke.Join == LineJoin.Miter && g.MiterLimit != stroke.MiterLimit)
        {
            content.MiterLimit(Math.Max(1, stroke.MiterLimit));
            g.MiterLimit = stroke.MiterLimit;
        }

        if (!Equals(g.Dash, stroke.Dash))
        {
            double[] intervals = stroke.Dash is null ? [] : [.. stroke.Dash.Intervals.Select(i => (double)i)];
            content.Dash(intervals, stroke.Dash?.Phase ?? 0);
            g.Dash = stroke.Dash;
        }
    }

    private void Finish(Stroke? stroke, FillRule rule)
    {
        if (pendingShadings is not null)
        {
            PaintShadings(rule);
        }
        else if (stroke is not null)
        {
            content.Stroke();
        }
        else
        {
            content.Fill(rule == FillRule.EvenOdd);
        }

        if (restoreAfterDraw)
        {
            content.Restore();
            restoreAfterDraw = false;
        }
    }

    private void WritePath(DrawingPath path)
    {
        WritePath(content, path);
    }

    /// <summary>Writes a path's contours, raising quadratic curves to cubics (exactly: a quadratic is a cubic).</summary>
    private static void WritePath(PdfContentWriter content, DrawingPath path)
    {
        ReadOnlySpan<Vector2> points = path.Points;
        int p = 0;
        Vector2 current = default;
        foreach (PathVerb verb in path.Verbs)
        {
            switch (verb)
            {
                case PathVerb.Move:
                    current = points[p++];
                    content.MoveTo(current.X, current.Y);
                    break;
                case PathVerb.Line:
                    current = points[p++];
                    content.LineTo(current.X, current.Y);
                    break;
                case PathVerb.Quad:
                    Vector2 control = points[p], end = points[p + 1];
                    p += 2;
                    Vector2 c1 = current + ((control - current) * (2f / 3)), c2 = end + ((control - end) * (2f / 3));
                    content.CurveTo(c1.X, c1.Y, c2.X, c2.Y, end.X, end.Y);
                    current = end;
                    break;
                case PathVerb.Cubic:
                    content.CurveTo(points[p].X, points[p].Y, points[p + 1].X, points[p + 1].Y, points[p + 2].X, points[p + 2].Y);
                    current = points[p + 2];
                    p += 3;
                    break;
                case PathVerb.Close:
                    content.ClosePath();
                    break;
            }
        }
    }

    /// <summary>The group drawing calls with the current transform go in: the open one when it has the same transform.</summary>
    private GraphicsGroup OpenGroup()
    {
        return OpenGroupWith(Matrix);
    }

    /// <summary>The group for drawing with a given transform: the open one when it has that transform.</summary>
    private GraphicsGroup OpenGroupWith(Matrix3x2 matrix)
    {
        if (group is not null && group.Matrix == matrix)
        {
            return group;
        }

        CloseGroup();
        content.Save();
        if (!matrix.IsIdentity)
        {
            content.Transform(matrix.M11, matrix.M12, matrix.M21, matrix.M22, matrix.M31, matrix.M32);
        }

        group = new GraphicsGroup(matrix);
        return group;
    }

    private void CloseGroup()
    {
        if (group is not null)
        {
            content.Restore();
            group = null;
        }
    }

    /// <summary>
    /// Draws a call that PDF cannot express into an image at the fallback resolution and places it (Phase 3 design Q14), or
    /// throws in strict mode. Egami's fallback raster scales a mask blur with its resolution, so the blur is as wide on the
    /// page as on a raster at one pixel per unit.
    /// </summary>
    private void Unsupported(Paint paint, Action<Canvas, Paint> draw)
    {
        string what = paint.Blur is not null ? "a blurred paint" : PdfBlendModes.ContainsKey(paint.BlendMode) ? paint.GetType().Name : $"the blend mode {paint.BlendMode}";
        if (options.Strict)
        {
            throw new NotSupportedException($"PDF cannot express {what}.");
        }

        Fallback(c => draw(c, paint), what, options.FallbackDpi / UnitsPerInch);
    }

    // The closures of a fallback draw are made here, not in the draw calls, so a call that needs none allocates none.
    private void UnsupportedRect(RectF rect, Stroke? stroke, Paint paint) => Unsupported(paint, (c, p) => Draw(c, rect, stroke, p));

    private void UnsupportedPath(DrawingPath path, Stroke? stroke, Paint paint) => Unsupported(paint, (c, p) => Draw(c, path, stroke, p));

    private static void Draw(Canvas canvas, RectF rect, Stroke? stroke, Paint paint)
    {
        if (stroke is null)
        {
            canvas.FillRect(rect, paint);
        }
        else
        {
            canvas.StrokeRect(rect, stroke, paint);
        }
    }

    private static void Draw(Canvas canvas, DrawingPath path, Stroke? stroke, Paint paint)
    {
        if (stroke is null)
        {
            canvas.FillPath(path, paint);
        }
        else
        {
            canvas.StrokePath(path, stroke, paint);
        }
    }

    /// <summary>Records a warning, counting repeats; in strict mode, anything drawn other than the call asked throws instead.</summary>
    private void Warn(PdfWarningCode code, string message)
    {
        if (code == PdfWarningCode.RasterFallback && options.Strict)
        {
            throw new NotSupportedException(message);
        }

        PdfWarning warning = new(code, message);
        if (warningIndex.TryGetValue(warning, out int index))
        {
            warnings[index] = (warning, warnings[index].Count + 1);
        }
        else
        {
            warningIndex[warning] = warnings.Count;
            warnings.Add((warning, 1));
        }
    }

    /// <summary>The graphics state written inside one group, so a state already set is not written again.</summary>
    private sealed class GraphicsGroup(Matrix3x2 matrix)
    {
        public Matrix3x2 Matrix { get; } = matrix;

        // Colours start unknown, so each group sets the first it uses: PDF's initial black is not always what a viewer has
        // (pdf.js starts a transparency group with the fill colour last set outside it, even one a Q undid).
        public (double R, double G, double B)? Fill { get; set; }

        public (double R, double G, double B)? Stroke { get; set; }

        public double Alpha { get; set; } = 1;

        public string Blend { get; set; } = "Normal";

        public float LineWidth { get; set; } = 1;

        public int Cap { get; set; }

        public int Join { get; set; }

        public float MiterLimit { get; set; } = 10;

        public DashPattern? Dash { get; set; }
    }
}
