using System.Numerics;
using System.Runtime.CompilerServices;

using Egami.Drawing;
using Egami.Pixels;

using Egap.Pdf.Images;

namespace Egap.Pdf.Rendering;

/// <summary>
/// Tiling patterns (8.7.3): the pattern cell is drawn once into an Egami picture by a renderer of its own, in pattern space
/// clipped to /BBox, and fills through a repeating picture paint whose tile is /XStep by /YStep. A coloured pattern keeps its
/// own colours; an uncoloured one paints everything in the colour given with the pattern, so its picture is made per colour.
/// Patterns inside pattern cells nest at most <see cref="MaxMaskDepth"/> deep.
/// </summary>
internal sealed partial class PageRenderer
{
    /// <summary>This render's cells that hold optional content, so they are not shared with other renders.</summary>
    private Dictionary<(PdfStream, CellKey), RecordedCell>? layeredCells;

    /// <summary>Whether this renderer records a pattern cell, replayed at other scales than it is recorded at.</summary>
    private bool recording;

    /// <summary>For a pattern cell: how many device units one of its units is where this recording is replayed.</summary>
    private float replayScale = 1;

    /// <summary>The replay scales, from the first up to the second, that draw this cell's lines as they were recorded.</summary>
    private float leastScale, mostScale = float.PositiveInfinity;

    /// <summary>
    /// Whether a length, in the units of what is drawn on, is under <paramref name="limit"/> device units. A pattern cell is
    /// measured where it is replayed, and keeps the scales that give the same answer.
    /// </summary>
    private bool ThinnerThan(float length, float limit)
    {
        if (!(length > 0))
        {
            return true;
        }

        bool thinner = !(length * replayScale >= limit);
        if (thinner)
        {
            Keep(0, limit / length);
        }
        else
        {
            Keep(limit / length, float.PositiveInfinity);
        }

        return thinner;
    }

    /// <summary>
    /// Narrows the replay scales to those from <paramref name="least"/> up to <paramref name="most"/>. The scale recorded at
    /// stays among them, however the division that gave the two was rounded.
    /// </summary>
    private void Keep(float least, float most)
    {
        leastScale = Math.Max(leastScale, Math.Min(least, replayScale));
        mostScale = Math.Min(mostScale, Math.Max(most, MathF.BitIncrement(replayScale)));
    }

    /// <summary>How much a matrix scales lengths, as its area does.</summary>
    private static float Scale(Matrix3x2 matrix)
    {
        return MathF.Sqrt(MathF.Abs(matrix.GetDeterminant()));
    }

    /// <summary>How many device units one unit of a pattern's space is, under its matrix.</summary>
    private float CellScale(PdfMatrix patternSpace)
    {
        return Device(patternSpace) is Matrix3x2 device ? Scale(device) * replayScale : replayScale;
    }

    /// <summary>For the cell of an uncoloured pattern: the colour every fill and stroke takes, whatever the content sets.</summary>
    private RgbaF32? uncolored;

    private PicturePaint? TilingPaint(PdfObject pattern, PdfColor color, double alpha, PdfMatrix drawing)
    {
        if (pattern is not PdfStream stream || stream.Dictionary.GetInt("PatternType") != 1)
        {
            Warn(PdfWarningCode.MalformedContent, $"The pattern /{color.Pattern?.Value} is neither a tiling nor a shading pattern.");
            return null;
        }

        PdfDictionary d = stream.Dictionary;
        double xStep = Math.Abs(d.GetNumber("XStep") ?? 0), yStep = Math.Abs(d.GetNumber("YStep") ?? 0);
        if (PdfRectangle.FromArray(d.Get<PdfArray>("BBox")) is not PdfRectangle box || box.IsEmpty || !(xStep > 0) || !(yStep > 0) || maskDepth >= MaxMaskDepth)
        {
            Warn(PdfWarningCode.MalformedContent, $"The tiling pattern /{color.Pattern?.Value} has no area or step, or nests too deep.");
            return null;
        }

        // An uncoloured pattern's colour comes with it, in the Pattern space's underlying space (8.7.3.3).
        RgbaF32 tint = default;
        if (d.GetInt("PaintType") == 2)
        {
            PdfObject? under = color.Space is PdfArray { Count: > 1 } space ? space.Get(1).Resolve() : null;
            if (under is null || colors.ToRgb(new PdfColor(under, color.Components), Resources, ColorContext.IntentOf(State.RenderingIntent)) is not RgbaF32 rgb)
            {
                Warn(PdfWarningCode.MalformedContent, $"The uncoloured pattern /{color.Pattern?.Value} has no colour to paint in.");
                return null;
            }

            tint = rgb;
        }

        PdfMatrix patternSpace = (PdfMatrix.FromArray(d.Get<PdfArray>("Matrix")) ?? PdfMatrix.Identity) * patternSpaces.Peek();
        if (Cell(stream, box, tint, d.GetInt("PaintType") == 2, null, CellScale(patternSpace), out _) is not Picture cell)
        {
            return null;
        }

        if (!drawing.TryInvert(out PdfMatrix fromUser))
        {
            return null;
        }

        PdfMatrix local = patternSpace * fromUser;
        Matrix3x2 localMatrix = new((float)local.A, (float)local.B, (float)local.C, (float)local.D, (float)local.E, (float)local.F);
        if (!Finite(localMatrix))
        {
            Warn(PdfWarningCode.MalformedContent, $"The tiling pattern /{color.Pattern?.Value} has a matrix out of range.");
            return null;
        }

        int columns = 1, rows = 1;
        if (Copies(box.Width, xStep) * Copies(box.Height, yStep) > MaxWrappedCopies)
        {
            Warn(PdfWarningCode.MalformedContent, $"The tiling pattern /{color.Pattern?.Value} has steps too small for its cell; only some of its copies are drawn.");
            ((xStep, columns), (yStep, rows)) = Coarsen(box, xStep, yStep);
        }

        RectF tile = new((float)box.Left, (float)box.Bottom, (float)(xStep * columns), (float)(yStep * rows));
        if (!tile.IsFinite || tile.IsEmpty)
        {
            Warn(PdfWarningCode.MalformedContent, $"The tiling pattern /{color.Pattern?.Value} has a cell or steps out of range.");
            return null;
        }

        if (box.Width > xStep || box.Height > yStep)
        {
            cell = Wrap(cell, box, tile, columns, rows);
        }

        return new PicturePaint(cell, TileMode.Repeat, TileMode.Repeat, tile)
        {
            LocalMatrix = localMatrix,
            Opacity = (float)alpha,
            BlendMode = BlendModeOf(State.BlendMode),
            Antialias = settings.AntialiasPaths,
        };
    }

    /// <summary>The most copies of a cell <see cref="Wrap"/> draws into one tile, against tiny steps under a large box.</summary>
    private const int MaxWrappedCopies = 4096;

    /// <summary>How many copies of a cell <see cref="Wrap"/> draws along one axis; a double, as a step near zero makes it huge.</summary>
    private static double Copies(double size, double step)
    {
        return 2 - Math.Ceiling(-size / (float)step);
    }

    /// <summary>
    /// Longer steps for a cell whose steps are so small under its box that more than <see cref="MaxWrappedCopies"/> copies
    /// would overlap in a tile, with the number of steps that make a tile. A step is the smallest multiple that keeps to the
    /// limit, so the copies left are some of those the pattern asks for, close enough to run together as all would; its tile
    /// spans the box, since one much thinner than a pixel would blur the other way too.
    /// </summary>
    private static ((double Step, int Count) X, (double Step, int Count) Y) Coarsen(PdfRectangle box, double xStep, double yStep)
    {
        double side = Math.Sqrt(MaxWrappedCopies), across = Copies(box.Width, xStep), up = Copies(box.Height, yStep);
        return across <= side ? ((xStep, 1), Longer(box.Height, yStep, MaxWrappedCopies / across))
            : up <= side ? (Longer(box.Width, xStep, MaxWrappedCopies / up), (yStep, 1))
            : (Longer(box.Width, xStep, side), Longer(box.Height, yStep, side));

        // The box before the tile and the tile itself take count copies each, and one ends the tile; one more is for rounding.
        static (double Step, int Count) Longer(double size, double step, double most)
        {
            int count = ((int)most - 2) / 2;
            double least = size / count, times = Math.Ceiling(least / step);
            return (double.IsFinite(times) ? Math.Max(step * times, least) : least, count);
        }
    }

    /// <summary>
    /// A cell whose box is larger than its step, folded into one tile of <paramref name="columns"/> by <paramref name="rows"/>
    /// steps: cells overlap their neighbours (8.7.3.1), so each tile shows the parts of every cell that reach into it. The
    /// caller keeps the copies to <see cref="MaxWrappedCopies"/>.
    /// </summary>
    private static Picture Wrap(Picture cell, PdfRectangle box, RectF tile, int columns, int rows)
    {
        float xStep = tile.Width / columns, yStep = tile.Height / rows;
        int left = (int)Math.Ceiling(-box.Width / xStep), up = (int)Math.Ceiling(-box.Height / yStep);
        PictureRecorder recorder = new(tile);
        recorder.ClipRect(tile, antialias: false);
        for (int i = left; i <= columns; i++)
        {
            for (int j = up; j <= rows; j++)
            {
                recorder.DrawPicture(cell, Matrix3x2.CreateTranslation(i * xStep, j * yStep));
            }
        }

        return recorder.Finish();
    }

    /// <summary>The on and off settings that change what a cell draws.</summary>
    private int CellSettings()
    {
        return (settings.AntialiasPaths ? 1 : 0) | (settings.AntialiasText ? 2 : 0) | (settings.AntialiasImages ? 4 : 0) | (settings.SystemFonts ? 8 : 0)
            | (settings.Text ? 16 : 0) | (settings.TransferFunctions ? 32 : 0) | (settings.Strict ? 64 : 0);
    }

    /// <summary>
    /// The pattern cell as a picture in pattern space, made once per pattern and colour; null when it cannot be drawn.
    /// <paramref name="scale"/> is the device units of one of the cell's, and <paramref name="cost"/> the operators one tile of
    /// it replays.
    /// </summary>
    private Picture? Cell(PdfStream pattern, PdfRectangle box, RgbaF32 tint, bool uncoloredPattern, Egami.Colors.InkColor? inkTint, float scale, out long cost)
    {
        // A cell drawn for plates keeps its inks, so it is recorded per ink set as well as per colour, and per setting that
        // changes what it draws. A pattern without resources of its own takes those it is used under.
        PdfDictionary? own = pattern.Dictionary.Get<PdfDictionary>("Resources");
        CellKey key = new(tint, inkTint?.ToString(), Inks, colors, CellSettings(), settings.MaxOperations, settings.MaxImagePixels, own is null ? Resources : null);
        if (layeredCells?.TryGetValue((pattern, key), out RecordedCell? here) == true && here.Fits(scale))
        {
            layered = true;
            cost = here.Cost;
            Measured(here, scale);
            return here.Picture;
        }

        Dictionary<CellKey, RecordedCell> byColor = cache.Cells.GetValue(pattern, _ => []);
        lock (byColor)
        {
            if (byColor.TryGetValue(key, out RecordedCell? known) && known.Fits(scale))
            {
                cost = known.Cost;
                Measured(known, scale);
                return known.Picture;
            }
        }

        Picture? picture = null;
        cost = 1;
        bool hasLayers = false;
        (float least, float most) = (0, float.PositiveInfinity);
        try
        {
            PictureRecorder recorder = new(new RectF((float)box.Left, (float)box.Bottom, (float)box.Width, (float)box.Height));
            PageRenderer inner = new(recorder, Matrix3x2.Identity, settings, cache)
            {
                maskDepth = maskDepth + 1,
                uncolored = uncoloredPattern ? tint : null,
                plates = plates,
                uncoloredInk = uncoloredPattern ? inkTint : null,
                recording = true,
                replayScale = scale,
                recorded = recorded,
                replaysLeftOut = replaysLeftOut,
                layeredCells = layeredCells ??= [],
            };
            // The pattern is read once or twice for all the cells it is drawn as, in whatever colours and settings.
            inner.SharedContent = SharedContent;
            PdfContent content = [.. ClipTo(box), .. ContentOf(pattern)];
            try
            {
                inner.Render(content, own ?? Resources, PdfMatrix.Identity, readOptions);
            }
            finally
            {
                hasLayers = inner.layered;
                (least, most) = (inner.leastScale, inner.mostScale);
                recorded = inner.recorded;
                replaysLeftOut = inner.replaysLeftOut;
                layered |= hasLayers;
                Collected.AddRange(inner.Collected);
                operations += inner.operations;
                cost = Math.Max(1, inner.operations + inner.replayed);
            }

            picture = recorder.Finish();
        }
        catch (Exception e) when (e is PdfException and not PdfLimitException || e is ArgumentException)
        {
            Warn(PdfWarningCode.MalformedContent, $"A tiling pattern's cell could not be drawn: {e.Message}");
        }

        RecordedCell cell = new(picture, cost, least, most);
        Measured(cell, scale);
        if (hasLayers)
        {
            (layeredCells ??= [])[(pattern, key)] = cell;
            return picture;
        }

        lock (byColor)
        {
            byColor[key] = cell;
        }

        return picture;
    }

    /// <summary>A cell that holds a cell drawn at <paramref name="scale"/> keeps to the scales that one was recorded for.</summary>
    private void Measured(RecordedCell cell, float scale)
    {
        float within = scale / replayScale;
        if (within > 0 && float.IsFinite(within))
        {
            Keep(cell.LeastScale / within, cell.MostScale / within);
        }
    }
}
