using System.Numerics;

using Egami;
using Egami.Colors;
using Egami.Drawing;
using Egami.Operations;
using Egami.Pixels;

using Egap.Pdf.Images;

namespace Egap.Pdf.Rendering;

/// <summary>
/// Drawing onto plates (Phase 8 design Q4, Build Plan tasks 6 and 7): on an <see cref="InkCanvas"/>, colours that print as
/// inks are painted as Egami ink colours (CMYK as process inks, Separation and DeviceN on their plates), images in those
/// spaces become ink rasters, shadings get ink stops and vertex inks, transparency groups blend their process part in the
/// group's colour space, and overprint and overprint mode pick the plates each paint prints on. Everything else is drawn
/// as sRGB, which the canvas converts into the process inks through its profile. Pattern fills of paths are drawn by
/// clipping to the path and replaying the pattern there, so their inks reach the plates.
/// </summary>
internal sealed partial class PageRenderer
{
    /// <summary>The most tiles a pattern fill replays on plates, against tiny steps over large areas.</summary>
    private const int MaxInkTiles = 1 << 18;

    /// <summary>The plates drawn on, for an ink canvas or a pattern cell recorded for one; null when drawing RGB.</summary>
    private InkMap? plates;

    /// <summary>How colours print on <see cref="plates"/> under the current transfer function.</summary>
    private InkMap? Inks => plates is not null && Transfer is TransferTable transfer ? cache.Inks(plates.Inks, transfer) : plates;

    /// <summary>
    /// The plates of image XObjects drawn in this render, by image, reduction, ink map and colour use, under the image cache's
    /// byte budget with the least recently used dropped first; disposed when the render ends.
    /// </summary>
    private Dictionary<(PdfStream, int, InkMap, ColorUse), LinkedListNode<InkImage>>? inkImages;

    private readonly LinkedList<InkImage> inkOrder = [];

    private long inkBytes;

    /// <summary>The most bytes of image plates this render has held.</summary>
    internal long PeakInkImageBytes { get; private set; }

    /// <summary>Frees the plates of the images this render made.</summary>
    private void ForgetInkImages()
    {
        foreach (InkImage image in inkOrder)
        {
            image.Raster.Dispose();
        }

        inkOrder.Clear();
        inkImages = null;
        inkBytes = 0;
    }

    /// <summary>
    /// Keeps an image's plates while they fit in the budget; false when they do not, and the caller disposes them. A dropped
    /// raster is disposed at once, as an ink canvas has drawn it by then.
    /// </summary>
    private bool KeepInkImage((PdfStream, int, InkMap, ColorUse) key, InkRaster raster)
    {
        long size = (long)raster.Width * raster.Height * (raster.Plates.Count + 1);
        if (size > settings.ImageCacheLimit)
        {
            return false;
        }

        while (inkBytes + size > settings.ImageCacheLimit && inkOrder.Last is LinkedListNode<InkImage> oldest)
        {
            inkOrder.RemoveLast();
            inkImages!.Remove(oldest.Value.Key);
            inkBytes -= oldest.Value.Bytes;
            oldest.Value.Raster.Dispose();
        }

        (inkImages ??= [])[key] = inkOrder.AddFirst(new InkImage(key, raster, size));
        inkBytes += size;
        PeakInkImageBytes = Math.Max(PeakInkImageBytes, inkBytes);
        return true;
    }

    private sealed record InkImage((PdfStream, int, InkMap, ColorUse) Key, InkRaster Raster, long Bytes);

    /// <summary>For the cell of an uncoloured pattern on plates: the ink colour every fill and stroke takes.</summary>
    private InkColor? uncoloredInk;

    /// <summary>The plates a paint prints on: every plate without overprint, else its own, its zero CMYK ones left out in mode 1.</summary>
    private Overprint OverprintOf(bool fill, InkPlan? plan, ImageColorSpace? space)
    {
        if (Inks is null || !(fill ? State.FillOverprint : State.StrokeOverprint))
        {
            return Overprint.Off;
        }

        // Overprint mode 1 applies to DeviceCMYK colour only (8.6.7).
        return State.OverprintMode == 1 && plan is { IsCmyk: true } && space is { IsDevice: true } ? Overprint.NonZero : Overprint.On;
    }

    /// <summary>
    /// The ink paint for a colour on plates: true with the paint (null when it marks nothing) when the colour prints as
    /// inks, false when it is drawn as sRGB.
    /// </summary>
    private bool InkPaint(PdfColor color, double alpha, bool fill, out Paint? paint)
    {
        paint = null;
        if (Inks is null)
        {
            return false;
        }

        if (uncoloredInk is InkColor tint)
        {
            paint = new SolidPaint(tint) { Opacity = (float)alpha, Antialias = settings.AntialiasPaths, BlendMode = BlendModeOf(State.BlendMode), Overprint = OverprintOf(fill, null, null) };
            return true;
        }

        // An uncoloured pattern's colour without inks (RGB, Lab) is painted as sRGB, whatever the cell sets.
        if (uncolored is not null)
        {
            return false;
        }

        if (color.Family == "Pattern" || colors.Space(color.Space, Resources, ColorContext.IntentOf(State.RenderingIntent)) is not ImageColorSpace space
            || Inks.Plan(space) is not InkPlan plan)
        {
            return false;
        }

        if (plan.PaintsNothing)
        {
            return true;
        }

        paint = new SolidPaint(plan.Color(Components(color, space)))
        {
            Opacity = (float)alpha,
            Antialias = settings.AntialiasPaths,
            BlendMode = BlendModeOf(State.BlendMode),
            Overprint = OverprintOf(fill, plan, space),
        };
        return true;
    }

    /// <summary>A colour's components, as many as its space has, missing or broken ones 0.</summary>
    private static double[] Components(PdfColor color, ImageColorSpace space)
    {
        double[] components = new double[Math.Max(space.Components, 1)];
        for (int i = 0; i < space.Components; i++)
        {
            components[i] = i < color.Components.Count && double.IsFinite(color.Components[i]) ? color.Components[i] : 0;
        }

        return components;
    }

    /// <summary>The ink colour of an uncoloured pattern's colour in its underlying space, or null to draw it as sRGB.</summary>
    private InkColor? UncoloredInk(PdfObject under, IReadOnlyList<double> components)
    {
        if (Inks is null || colors.Space(under, Resources, ColorContext.IntentOf(State.RenderingIntent)) is not ImageColorSpace space || Inks.Plan(space) is not InkPlan plan)
        {
            return null;
        }

        return plan.Color(Components(new PdfColor(under, components), space));
    }

    /// <summary>
    /// A group's blending colour space on plates (11.4.7): an RGB or gray group blends its process part in that space, a
    /// CMYK group (or one without /CS) in the inks themselves.
    /// </summary>
    private ColorProfile? GroupSpace(PdfDictionary group, PdfDictionary? resources)
    {
        if (Inks is null || group.Get("CS")?.Resolve() is not PdfObject cs || colors.Space(cs, resources, RenderingIntent.RelativeColorimetric) is not ImageColorSpace space)
        {
            return null;
        }

        return space.Family switch
        {
            ColorFamily.Rgb or ColorFamily.Lab => space.Profile is { Model: ColorModel.Rgb } profile ? profile : ColorProfile.Srgb,
            ColorFamily.Gray => space.Profile is { Model: ColorModel.Gray } gray ? gray : ColorProfile.GraySrgb,
            _ => null,
        };
    }

    /// <summary>
    /// Draws an image onto plates; false when it does not print as inks or the canvas is not an ink canvas, and it is drawn
    /// as sRGB instead. An overprinting image in spot colourants replaces what its plates hold, and the plates it does not
    /// name keep what is below (8.6.7).
    /// </summary>
    private bool DrawInkImage(PdfImage source, PdfImageOptions options, ColorUse use, PdfGraphicsState state, PdfName? name, PdfStream? stream, int reduction)
    {
        if (Inks is null || canvas is not InkCanvas ink)
        {
            return false;
        }

        ImageColorSpace? space = source.ColorSpace is PdfObject spaceObject ? colors.Space(spaceObject, Resources, ColorContext.IntentOf(state.RenderingIntent)) : null;
        InkPlan? plan = space is null ? null : Inks.Plan(space);
        InkRaster raster;
        bool kept = false;
        try
        {
            // Every other image converts from sRGB into the process inks here, onto plates of the whole ink set, so it
            // knocks out the spot plates below it as well. An XObject's plates are made once per render, however often it is drawn.
            (PdfStream, int, InkMap, ColorUse) key = (stream!, reduction, Inks, use);
            if (stream is not null && inkImages?.TryGetValue(key, out LinkedListNode<InkImage>? known) == true)
            {
                inkOrder.Remove(known);
                inkOrder.AddFirst(known);
                raster = known.Value.Raster;
                kept = true;
            }
            else
            {
                raster = plan is not null ? ImageDecoder.DecodeInks(source, options, plan, Inks.Inks)
                    : stream is not null && cache.Images.GetOrDecode(stream, reduction, use, settings.ImageCacheLimit, () => source.ToRaster(options)) is Raster<Rgba8> decoded
                        ? SrgbToPlates(decoded, owned: false) : SrgbToPlates(source.ToRaster<Rgba8>(options), owned: true);
                kept = stream is not null && KeepInkImage(key, raster);
            }
        }
        catch (Egami.EgamiException e)
        {
            Warn(PdfWarningCode.MalformedContent, $"The image {(name is null ? "inline" : "/" + name.Value)} could not be drawn: {e.Message}");
            return true;
        }
        catch (PdfException e) when (e is not PdfLimitException)
        {
            Warn(PdfWarningCode.MalformedContent, $"The image {(name is null ? "inline" : "/" + name.Value)} could not be drawn: {e.Message}");
            return true;
        }

        // A cached raster from a render with a larger limit is left out as a new one would be.
        using (kept ? null : raster)
        {
            if ((long)raster.Width * raster.Height > settings.MaxImagePixels)
            {
                Warn(PdfWarningCode.MalformedContent, $"The image {(name is null ? "inline" : "/" + name.Value)} has more pixels than the limit of {settings.MaxImagePixels:N0}; it was left out.");
                return true;
            }

            if (Begin(state, 0, ImageSpace * state.Matrix) is not int restore)
            {
                return true;
            }

            float wide = new Vector2(canvas.Matrix.M11, canvas.Matrix.M12).Length(), high = new Vector2(canvas.Matrix.M21, canvas.Matrix.M22).Length();
            bool interpolate = source.Interpolate || wide < raster.Width || high < raster.Height;
            SamplingOptions sampling = new() { Filter = !settings.AntialiasImages ? ResampleFilter.Nearest : interpolate ? ResampleFilter.Bilinear : ResampleFilter.Nearest };
            Overprint overprint = OverprintOf(fill: true, plan, space);
            RectF unit = new(0, 0, 1, 1);
            if (overprint != Overprint.Off && plan is { IsCmyk: false, PaintsNothing: false })
            {
                OverprintImage(raster, plan, unit, sampling, state);
            }
            else
            {
                ink.DrawImage(raster, unit, sampling, new SolidPaint(new RgbaF32(1, 1, 1, 1))
                {
                    Opacity = (float)state.FillAlpha,
                    BlendMode = BlendModeOf(state.BlendMode),
                    Overprint = overprint,
                    Antialias = settings.AntialiasImages,
                });
            }

            End(restore);
        }

        return true;
    }

    /// <summary>
    /// An overprinting image in spot colourants: each plate it names is emptied where the image is, then filled to the image's
    /// tint, so that tint 0 clears it; the other plates keep what is below. The two paints are one object, a layer with the
    /// image's alpha as its mask where the image is not opaque everywhere.
    /// </summary>
    private void OverprintImage(InkRaster raster, InkPlan plan, RectF unit, SamplingOptions sampling, PdfGraphicsState state)
    {
        bool opaque = true;
        for (int y = 0; y < raster.Height && opaque; y++)
        {
            opaque = raster.Alpha.Row8(y)[..raster.Width].IndexOfAnyExcept((byte)255) < 0;
        }

        BlendMode blend = BlendModeOf(state.BlendMode);
        using Raster<Rgba8>? shape = opaque ? null : AlphaMask(raster.Width, raster.Height, raster.Alpha, null);
        bool layer = !opaque || state.FillAlpha < 1 || blend != BlendMode.SourceOver;
        int saved = canvas.SaveCount;
        if (layer)
        {
            SoftMask? soft = null;
            if (shape is not null)
            {
                SolidPaint white = new(new RgbaF32(1, 1, 1, 1)) { Antialias = settings.AntialiasImages };
                soft = new SoftMask(c => c.DrawImageMask(shape, unit, white, sampling), SoftMaskKind.Alpha);
            }

            // Not isolated, so the plates the image does not name keep what is below them.
            saved = canvas.SaveLayer(new LayerOptions { Isolated = false, Opacity = (float)state.FillAlpha, BlendMode = blend, Mask = soft });
        }

        canvas.FillRect(unit, new SolidPaint(InkColor.Mix([.. plan.Colorants.Select(c => new InkTint(c, 0))])) { Overprint = Overprint.On, Antialias = settings.AntialiasImages });
        foreach (Colorant colorant in plan.Colorants)
        {
            if (raster.Plate(colorant.Name) is not InkPlate plate)
            {
                continue;
            }

            using Raster<Rgba8> mask = AlphaMask(raster.Width, raster.Height, plate, opaque ? null : raster.Alpha);
            canvas.DrawImageMask(mask, unit, new SolidPaint(InkColor.Mix(new InkTint(colorant, 1))) { Overprint = Overprint.On, Antialias = settings.AntialiasImages }, sampling);
        }

        if (layer)
        {
            canvas.RestoreToCount(saved);
        }
    }

    /// <summary>A plate as an image's alpha; premultiplied by <paramref name="alpha"/>, when it is given, that is undone.</summary>
    private static Raster<Rgba8> AlphaMask(int width, int height, InkPlate plate, InkPlate? alpha)
    {
        Raster<Rgba8> mask = Raster.Create<Rgba8>(width, height);
        for (int y = 0; y < height; y++)
        {
            Span<Rgba8> row = mask.Row(y);
            Span<byte> values = plate.Row8(y);
            Span<byte> premultiplied = alpha is null ? default : alpha.Row8(y);
            for (int x = 0; x < width; x++)
            {
                int value = values[x];
                if (alpha is not null && premultiplied[x] is > 0 and < 255)
                {
                    value = Math.Min(255, ((value * 255) + (premultiplied[x] / 2)) / premultiplied[x]);
                }

                row[x] = new Rgba8(0, 0, 0, (byte)value);
            }
        }

        return mask;
    }

    /// <summary>An sRGB image as plates of the ink set: its colours in the process inks, premultiplied by its alpha.</summary>
    private InkRaster SrgbToPlates(Raster<Rgba8> image, bool owned)
    {
        using (owned ? image : null)
        {
            InkRaster raster = new(Inks!.Inks, image.Width, image.Height);
            ColorTransform transform = Inks.FromSrgb;
            InkPlate?[] process = [raster.Plate("Cyan"), raster.Plate("Magenta"), raster.Plate("Yellow"), raster.Plate("Black")];
            Rgb8[] rgb = new Rgb8[image.Width];
            Cmyk8[] cmyk = new Cmyk8[image.Width];
            for (int y = 0; y < image.Height; y++)
            {
                Span<Rgba8> row = image.Row(y);
                Span<byte> alpha = raster.Alpha.Row8(y);
                for (int x = 0; x < row.Length; x++)
                {
                    rgb[x] = new Rgb8(row[x].R, row[x].G, row[x].B);
                    alpha[x] = row[x].A;
                }

                transform.Apply<Rgb8, Cmyk8>(rgb, cmyk);
                for (int x = 0; x < row.Length; x++)
                {
                    int a = row[x].A;
                    Cmyk8 c = cmyk[x];
                    if (process[0] is InkPlate cyan)
                    {
                        cyan.Row8(y)[x] = (byte)((c.C * a + 127) / 255);
                    }

                    if (process[1] is InkPlate magenta)
                    {
                        magenta.Row8(y)[x] = (byte)((c.M * a + 127) / 255);
                    }

                    if (process[2] is InkPlate yellow)
                    {
                        yellow.Row8(y)[x] = (byte)((c.Y * a + 127) / 255);
                    }

                    if (process[3] is InkPlate black)
                    {
                        black.Row8(y)[x] = (byte)((c.K * a + 127) / 255);
                    }
                }
            }

            return raster;
        }
    }

    /// <summary>The furthest tile from a pattern's origin, in steps, that is drawn.</summary>
    private const double MaxTileIndex = 1e15;

    /// <summary>
    /// The most operators one render replays in tiles on plates: each fill keeps to <see cref="MaxInkTiles"/>, but the cells
    /// of patterns inside patterns multiply.
    /// </summary>
    internal const long MaxReplayedOperators = 50_000_000;

    /// <summary>
    /// The most tiles one render records inside pattern cells, for patterns in patterns. Each is held in memory with its
    /// cell, so it counts as 48 of the operators of <see cref="MaxReplayedOperators"/>.
    /// </summary>
    private const long MaxRecordedTiles = MaxReplayedOperators / 48;

    private long replayed;

    private long recorded;

    private bool replaysLeftOut;

    /// <summary>Counts the operators a fill's tiles replay; false when that passes a limit, and the fill is left out.</summary>
    private bool Replays(long tiles, long cost)
    {
        bool room = !recording || tiles <= MaxRecordedTiles - recorded;
        if (room && tiles * cost <= MaxReplayedOperators - replayed)
        {
            replayed += tiles * cost;
            recorded += recording ? tiles : 0;
            return true;
        }

        // What a cell leaves out for tiles other cells recorded depends on this render, so it is not shared with others.
        layered |= !room;
        string message = $"The page's tiling patterns draw more than {MaxReplayedOperators:N0} operators in their tiles; some fills were left out.";
        if (settings.Strict)
        {
            throw new PdfLimitException(nameof(MaxReplayedOperators), message);
        }

        if (!replaysLeftOut)
        {
            replaysLeftOut = true;
            Warn(PdfWarningCode.MalformedContent, message);
        }

        return false;
    }

    /// <summary>Whether a colour is a pattern drawn on plates by clipping to the shape and replaying the pattern there.</summary>
    private bool PatternOnPlates(PdfColor color)
    {
        return Inks is not null && uncoloredInk is null && uncolored is null && color.Family == "Pattern";
    }

    /// <summary>
    /// A stroke's outline as a path to fill, for a pattern stroked on plates: a hairline is outlined one device pixel wide.
    /// Null when the outline does not fit in float coordinates.
    /// </summary>
    private Egami.Drawing.Path? StrokeOutline(Egami.Drawing.Path path, Stroke stroke)
    {
        float scale = Scale(canvas.Matrix);
        if (!(scale > 0 && float.IsFinite(scale)))
        {
            return null;
        }

        if (stroke.IsHairline)
        {
            // One device unit wide where it is replayed, so a cell holding it is recorded for this scale alone.
            (leastScale, mostScale) = (replayScale, MathF.BitIncrement(replayScale));
        }

        try
        {
            return (stroke.IsHairline ? stroke with { Width = 1 / (scale * replayScale) } : stroke).ToPath(path, scale);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// A box in the canvas's current user space cut to the clips in force and the canvas, so tiles that cannot show are not
    /// counted or drawn.
    /// </summary>
    private RectF Visible(RectF bounds)
    {
        if (!Matrix3x2.Invert(canvas.Matrix, out Matrix3x2 fromDevice))
        {
            return bounds;
        }

        RectF device = BoundsUnder(bounds, canvas.Matrix);
        if (canvas is InkCanvas ink)
        {
            device = Cut(device, new RectF(0, 0, ink.Raster.Width, ink.Raster.Height));
        }

        // The clips on the canvas: a path's own W or W* is not one of them until it is painted.
        foreach (PdfClipPath clip in applied)
        {
            if (Device(clip.Matrix) is Matrix3x2 matrix && Finite(clip.Path))
            {
                device = Cut(device, BoundsUnder(ToPath(clip.Path, FillRule.NonZero).Bounds, matrix));
            }
        }

        return device.IsEmpty ? default : BoundsUnder(device, fromDevice);

        static RectF Cut(RectF a, RectF b)
        {
            float left = Math.Max(a.Left, b.Left), top = Math.Max(a.Top, b.Top);
            float right = Math.Min(a.Right, b.Right), bottom = Math.Min(a.Bottom, b.Bottom);
            return right > left && bottom > top ? new RectF(left, top, right - left, bottom - top) : default;
        }

        static RectF BoundsUnder(RectF box, Matrix3x2 m)
        {
            Vector2 a = Vector2.Transform(new Vector2(box.Left, box.Top), m), b = Vector2.Transform(new Vector2(box.Right, box.Top), m);
            Vector2 c = Vector2.Transform(new Vector2(box.Left, box.Bottom), m), d = Vector2.Transform(new Vector2(box.Right, box.Bottom), m);
            Vector2 least = Vector2.Min(Vector2.Min(a, b), Vector2.Min(c, d)), most = Vector2.Max(Vector2.Max(a, b), Vector2.Max(c, d));
            return new RectF(least.X, least.Y, most.X - least.X, most.Y - least.Y);
        }
    }

    /// <summary>
    /// Fills a path with a pattern on plates: the path becomes a clip and the pattern is drawn inside it, a shading as its
    /// gradient or mesh, a tiling pattern as its cell replayed once per tile; false when the pattern cannot be read. Strokes
    /// and glyphs take this path too, as their outlines, since a picture paint would draw the cell's inks as sRGB.
    /// <paramref name="drawing"/> is the user space the canvas matrix maps to the page.
    /// </summary>
    private bool FillPatternWithInks(Egami.Drawing.Path path, PdfColor color, double alpha, PdfMatrix drawing, bool fill = true, bool? antialias = null)
    {
        bool smooth = antialias ?? settings.AntialiasPaths;
        if (color.Pattern is not PdfName patternName || Resources?.Get<PdfDictionary>("Pattern")?.Get(patternName)?.Resolve() is not PdfObject pattern)
        {
            return false;
        }

        PdfDictionary dictionary = pattern as PdfDictionary ?? (pattern as PdfStream)?.Dictionary ?? [];
        PdfMatrix space = (PdfMatrix.FromArray(dictionary.Get<PdfArray>("Matrix")) ?? PdfMatrix.Identity) * patternSpaces.Peek();
        if (!drawing.TryInvert(out PdfMatrix fromUser))
        {
            return false;
        }

        PdfMatrix local = space * fromUser;
        Matrix3x2 toUser = new((float)local.A, (float)local.B, (float)local.C, (float)local.D, (float)local.E, (float)local.F);
        if (!Finite(toUser))
        {
            return false;
        }

        if (dictionary.GetInt("PatternType") == 2)
        {
            if (dictionary.Get("Shading")?.Resolve() is not PdfObject shading || Shading(shading) is not ShadingPaint ready)
            {
                return false;
            }

            int saved = canvas.Save();
            canvas.ClipPath(path, ClipOp.Intersect, smooth);
            canvas.SetMatrix(toUser * canvas.Matrix);
            bool grouped = false;
            if (ready.Background is RgbaF32 background && background.A > 0)
            {
                // The background and the shading are one object: under an alpha or blend mode they are drawn in one layer.
                BlendMode mode = BlendModeOf(State.BlendMode);
                if (alpha < 1 || mode != BlendMode.SourceOver)
                {
                    // Not isolated, so that what overprints in it keeps the plates it does not name.
                    canvas.SaveLayer(new LayerOptions { Isolated = false, Opacity = (float)alpha, BlendMode = mode });
                    grouped = true;
                }

                SolidPaint under = ready.InkBackground is InkColor inked ? new SolidPaint(inked) : new SolidPaint(background);
                canvas.DrawPaint(under with { Overprint = OverprintOf(fill, null, null) });
            }

            if (ready.BBox is PdfRectangle box)
            {
                canvas.ClipRect(new RectF((float)box.Left, (float)box.Bottom, (float)box.Width, (float)box.Height), ClipOp.Intersect, smooth);
            }

            if (ready.Paint is Paint gradient)
            {
                // In the layer the shading covers its background; the layer takes the alpha and the blend mode.
                Paint shaded = Shaded(gradient, grouped ? 1 : alpha, Matrix3x2.Identity) with { Overprint = OverprintOf(fill, null, null) };
                canvas.DrawPaint(grouped ? shaded with { BlendMode = BlendMode.SourceOver } : shaded);
            }
            else
            {
                DrawMesh(ready, grouped ? 1 : alpha, layered: grouped);
            }

            canvas.RestoreToCount(saved);
            return true;
        }

        if (pattern is not PdfStream stream || stream.Dictionary.GetInt("PatternType") != 1)
        {
            return false;
        }

        PdfDictionary d = stream.Dictionary;
        double xStep = Math.Abs(d.GetNumber("XStep") ?? 0), yStep = Math.Abs(d.GetNumber("YStep") ?? 0);
        if (PdfRectangle.FromArray(d.Get<PdfArray>("BBox")) is not PdfRectangle cellBox || cellBox.IsEmpty || !(xStep > 0) || !(yStep > 0) || maskDepth >= MaxMaskDepth)
        {
            return false;
        }

        RgbaF32 tint = default;
        InkColor? inkTint = null;
        bool uncoloredPattern = d.GetInt("PaintType") == 2;
        if (uncoloredPattern)
        {
            PdfObject? under = color.Space is PdfArray { Count: > 1 } withBase ? withBase.Get(1).Resolve() : null;
            if (under is null)
            {
                return false;
            }

            inkTint = UncoloredInk(under, color.Components);
            tint = colors.ToRgb(new PdfColor(under, color.Components), Resources, ColorContext.IntentOf(State.RenderingIntent)) ?? default;
        }

        if (Cell(stream, cellBox, tint, uncoloredPattern, inkTint, CellScale(space), out long cost) is not Picture cell)
        {
            return false;
        }

        // The tiles that reach what shows of the path: its bounds within the clips and the canvas, taken into pattern space.
        if (!Matrix3x2.Invert(toUser, out Matrix3x2 toPattern))
        {
            return false;
        }

        RectF bounds = Visible(path.Bounds);
        if (bounds.IsEmpty)
        {
            return true;
        }

        Vector2[] corners = [new(bounds.Left, bounds.Top), new(bounds.Right, bounds.Top), new(bounds.Left, bounds.Bottom), new(bounds.Right, bounds.Bottom)];
        Vector2[] inPattern = [.. corners.Select(c => Vector2.Transform(c, toPattern))];
        double minX = inPattern.Min(p => p.X), maxX = inPattern.Max(p => p.X), minY = inPattern.Min(p => p.Y), maxY = inPattern.Max(p => p.Y);
        double west = Math.Floor((minX - cellBox.Right) / xStep), east = Math.Ceiling((maxX - cellBox.Left) / xStep);
        double south = Math.Floor((minY - cellBox.Top) / yStep), north = Math.Ceiling((maxY - cellBox.Bottom) / yStep);

        // Counted before the numbers become integers, which those of a step near zero do not fit; not a number is too many too.
        if (!((east - west + 1) * (north - south + 1) <= MaxInkTiles) || !double.IsFinite(minX + maxX + minY + maxY))
        {
            Warn(PdfWarningCode.MalformedContent, $"The tiling pattern /{color.Pattern.Value} has too many tiles to draw on plates; its colours were converted from sRGB into the process inks.");
            return false;
        }

        // Tiles far from the pattern's origin have numbers an integer cannot count through, nor a float place.
        if (!(Math.Max(Math.Abs(west), Math.Abs(east)) <= MaxTileIndex && Math.Max(Math.Abs(south), Math.Abs(north)) <= MaxTileIndex))
        {
            return false;
        }

        long i0 = (long)west, i1 = (long)east, j0 = (long)south, j1 = (long)north;
        if (!Replays((i1 - i0 + 1) * (j1 - j0 + 1), cost))
        {
            return true;
        }

        int restore = canvas.Save();
        canvas.ClipPath(path, ClipOp.Intersect, smooth);
        bool layered = alpha < 1 || State.BlendMode.Value is not ("Normal" or "Compatible");
        if (layered)
        {
            // Not isolated, so that what overprints in the cells keeps the plates it does not name.
            canvas.SaveLayer(new LayerOptions { Isolated = false, Opacity = (float)alpha, BlendMode = BlendModeOf(State.BlendMode) });
        }

        canvas.SetMatrix(toUser * canvas.Matrix);
        Matrix3x2 pattern0 = canvas.Matrix;
        for (long i = i0; i <= i1; i++)
        {
            for (long j = j0; j <= j1; j++)
            {
                canvas.DrawPicture(cell, Matrix3x2.CreateTranslation((float)(i * xStep), (float)(j * yStep)));
                canvas.SetMatrix(pattern0);
            }
        }

        canvas.RestoreToCount(restore);
        return true;
    }
}
