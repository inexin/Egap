using System.Globalization;

using Egap.Pdf.Content;
using Egap.Pdf.Objects;

namespace Egap.Pdf.PostScript;

/// <summary>
/// Text, Type 3 glyph capture and image masks on the PDF device. Glyphs are shown in device space, each with the text
/// matrix that places its font's glyph space: one <c>Tm</c> where a glyph does not follow on from the one before, in between
/// <c>TJ</c> adjustments along the line, so lines keep PostScript's advances whatever the font's own widths. A Type 3 glyph is
/// captured once into its own content stream: the device writes to a fresh target whose points are taken back from device
/// space to the glyph's space, and whose colours are left out when the glyph was cached without colour.
/// </summary>
internal sealed partial class PostScriptPdfDevice
{
    /// <summary>The largest image mask written inline in the content; larger ones become XObjects.</summary>
    private const int MaxInlineImage = 4096;

    private readonly Dictionary<PdfReference, string> fontNames = [];
    private readonly Stack<Target> targets = new();
    private readonly List<(byte[] Codes, double Adjustment)> pendingText = [];
    private readonly List<byte> pendingCodes = [];
    private int imageCount;

    /// <summary>Image masks by their size, polarity and data: a glyph built for every show makes the same one each time.</summary>
    private readonly Dictionary<(int Width, int Height, bool Polarity, string Data), (string Name, PdfReference Image)> imageMasks = [];

    /// <summary>Maps device space to the glyph space of the glyph being captured; null outside a capture.</summary>
    private PsMatrix? capture;

    /// <summary>The clip in force when the capture began, which the glyph does not carry.</summary>
    private PsClip? captureClip;

    /// <summary>Whether the glyph being captured was cached without colour, so its content sets none.</summary>
    private bool uncolored;

    private bool inText;
    private PdfReference? textFont;
    private PsMatrix textMatrix;
    private double penX, penY;
    private bool textPlaced;
    private int textMode;

    /// <summary>What the open run of glyphs was begun with: a glyph shown in another state starts a new run.</summary>
    private TextState textState;

    private readonly record struct TextState(
        PsColorSpace Space, double[] Color, PsClip? Clip, bool Overprint, bool StrokeAdjust,
        double LineWidth, int Cap, int Join, double Miter, double Flatness);

    /// <summary>What a capture replaces, given back when it ends.</summary>
    private sealed record Target(
        PdfContentWriter Content, PdfDictionary ColorSpaces, PdfDictionary GraphicsStates, PdfDictionary Fonts, PdfDictionary XObjects,
        PsClip[] Clips, Emitted[] SavedEmitted, Emitted Emitted, bool Marks, PsMatrix? Capture, PsClip? CaptureClip, bool Uncolored);

    /// <summary>Whether a glyph is being captured.</summary>
    public bool Capturing => capture is not null;

    /// <summary>
    /// Starts capturing a Type 3 glyph: what is painted from here goes to the glyph's content, its points mapped by
    /// <paramref name="deviceToGlyph"/>, until <see cref="EndGlyph"/>.
    /// </summary>
    public void BeginGlyph(PsMatrix deviceToGlyph, PsClip? clip)
    {
        EndText();
        targets.Push(new Target(content, colorSpaces, graphicsStates, fonts, xObjects, [.. appliedClips], [.. savedEmitted], emitted, marks, capture, captureClip, uncolored));
        content = new PdfContentWriter();
        colorSpaces = [];
        graphicsStates = [];
        fonts = [];
        xObjects = [];
        appliedClips.Clear();
        savedEmitted.Clear();

        // The glyph is drawn in whatever graphics state its text is shown in, so it sets the line style it needs.
        emitted = Emitted.Initial with { Cap = -1, Join = -1, Miter = double.NaN, Dash = "\0", Flatness = double.NaN };
        marks = false;
        capture = deviceToGlyph;
        snapDecimals = DecimalsFor(deviceToGlyph);
        captureClip = clip;

        // In a glyph without colour, the glyphs it shows have none of their own either.
    }

    // A glyph's coordinates go to device space and back, which leaves rounding noise that depends on where it is shown. They
    // are rounded to a millionth of a device unit, so a glyph built at two places has the same content.
    private int snapDecimals = 15;

    private static int DecimalsFor(in PsMatrix deviceToGlyph)
    {
        double unit = Math.Sqrt(Math.Abs(deviceToGlyph.Determinant));
        return unit > 0 && double.IsFinite(unit) ? (int)Math.Clamp(Math.Ceiling(6 - Math.Log10(unit)), 0, 15) : 15;
    }

    private PsMatrix Snap(in PsMatrix m)
    {
        double least = 1e-9 * (Math.Abs(m.A) + Math.Abs(m.B) + Math.Abs(m.C) + Math.Abs(m.D));
        double linear(double v) => Math.Abs(v) < least ? 0 : v;
        return new PsMatrix(linear(m.A), linear(m.B), linear(m.C), linear(m.D), Math.Round(m.E, snapDecimals), Math.Round(m.F, snapDecimals));
    }

    /// <summary>Marks the glyph being captured as cached without colour (<c>setcachedevice</c>): colours from here are left out.</summary>
    public void SetUncolored()
    {
        uncolored = true;
    }

    /// <summary>Ends the capture: the glyph's content (its clips closed) and the resources it uses.</summary>
    public (byte[] Content, PdfDictionary Resources) EndGlyph()
    {
        EndText();
        ApplyClip(captureClip);
        byte[] glyph = content.ToArray();
        PdfDictionary resources = [];
        AddResources(resources, "ColorSpace", colorSpaces);
        AddResources(resources, "ExtGState", graphicsStates);
        AddResources(resources, "Font", fonts);
        AddResources(resources, "XObject", xObjects);
        Target t = targets.Pop();
        content = t.Content;
        colorSpaces = t.ColorSpaces;
        graphicsStates = t.GraphicsStates;
        fonts = t.Fonts;
        xObjects = t.XObjects;
        appliedClips.Clear();
        appliedClips.AddRange(t.Clips);
        savedEmitted.Clear();
        savedEmitted.AddRange(t.SavedEmitted);
        emitted = t.Emitted;
        marks = t.Marks;
        capture = t.Capture;
        snapDecimals = capture is { } outer ? DecimalsFor(outer) : 15;
        captureClip = t.CaptureClip;
        uncolored = t.Uncolored;
        return (glyph, resources);
    }

    private static void AddResources(PdfDictionary resources, string kind, PdfDictionary entries)
    {
        if (entries.Count > 0)
        {
            resources[kind] = entries.Clone();
        }
    }

    /// <summary>Whether a glyph painted as <see cref="BeginText"/> says can join the open run: one is open, in the same state.</summary>
    public bool ContinuesText(PsGraphicsState state, int mode, double lineWidth)
    {
        return inText && textMode == mode
            && ReferenceEquals(textState.Clip, state.Clip)
            && (mode == 3 || (ReferenceEquals(textState.Space, state.ColorSpace) && textState.Color.AsSpan().SequenceEqual(state.Color)))
            && textState.Overprint == state.Overprint && textState.StrokeAdjust == state.StrokeAdjust
            && (mode != 1 || (textState.LineWidth == lineWidth && textState.Cap == state.LineCap && textState.Join == state.LineJoin
                && textState.Miter == state.MiterLimit && textState.Flatness == state.Flatness));
    }

    /// <summary>
    /// Starts a run of glyphs painted as <paramref name="mode"/> gives (0 fill, 1 stroke with a pen
    /// <paramref name="lineWidth"/> device units wide, 3 invisible) in the state's colour and clip.
    /// </summary>
    public bool BeginText(PostScriptInterpreter interpreter, PsGraphicsState state, int mode, double lineWidth)
    {
        EndText();
        ApplyClip(state.Clip);
        if (mode != 3 && !SetColor(interpreter, state, stroke: mode == 1))
        {
            return false;
        }

        SetGraphicsState(state);
        if (mode == 1)
        {
            double width = capture is { } c ? lineWidth * Math.Sqrt(Math.Abs(c.Determinant)) : lineWidth;
            SetLineStyle(width, state, null, 1, state.Flatness);
        }

        content.BeginText();
        if (mode != 0)
        {
            content.TextRenderMode(mode);
        }

        inText = true;
        textFont = null;
        textPlaced = false;
        textMode = mode;
        textState = new TextState(state.ColorSpace, state.Color, state.Clip, state.Overprint, state.StrokeAdjust, lineWidth, state.LineCap, state.LineJoin, state.MiterLimit, state.Flatness);
        return true;
    }

    /// <summary>
    /// Shows one glyph: <paramref name="codes"/> in <paramref name="font"/>, its text space placed in device space by
    /// <paramref name="matrix"/>, the pen then moving <paramref name="advance"/> text-space units along the text x axis.
    /// </summary>
    public void ShowGlyph(PdfReference font, PsMatrix matrix, ReadOnlySpan<byte> codes, double advance)
    {
        if (!inText)
        {
            return;
        }

        if (capture is { } toGlyph)
        {
            matrix = Snap(matrix.Multiply(toGlyph));
        }

        if (!matrix.IsFinite || Math.Abs(matrix.E) > MaxCoordinate || Math.Abs(matrix.F) > MaxCoordinate)
        {
            return;
        }

        if (!ReferenceEquals(font, textFont) && !font.Equals(textFont))
        {
            FlushText();
            content.Font(FontResource(font), 1);
            textFont = font;
        }

        bool follows = false;
        if (textPlaced && SameLinear(matrix, textMatrix) && textMatrix.TryInvert(out PsMatrix inverse))
        {
            // Where this glyph sits from the pen, in text space: along the line it is a TJ adjustment.
            (double tx, double ty) = inverse.TransformDistance(matrix.E - penX, matrix.F - penY);
            if (Math.Abs(ty) < 1e-6 && Math.Abs(tx) < 1e6)
            {
                follows = true;
                if (Math.Abs(tx) > 1e-6)
                {
                    pendingText.Add(([.. pendingCodes], Math.Round(-tx * 1000, 3)));
                    pendingCodes.Clear();
                }
            }
        }

        if (!follows)
        {
            FlushText();
            content.TextMatrix(matrix.A, matrix.B, matrix.C, matrix.D, matrix.E, matrix.F);
            textMatrix = matrix;
            textPlaced = true;
            penX = matrix.E;
            penY = matrix.F;
        }

        pendingCodes.AddRange(codes);
        (double dx, double dy) = textMatrix.TransformDistance(advance, 0);
        penX = matrix.E + dx;
        penY = matrix.F + dy;
        if (textMode != 3)
        {
            marks = true;
        }
    }

    private static bool SameLinear(in PsMatrix a, in PsMatrix b)
    {
        double scale = Math.Abs(a.A) + Math.Abs(a.B) + Math.Abs(a.C) + Math.Abs(a.D);
        double eps = 1e-9 * Math.Max(scale, 1e-12);
        return Math.Abs(a.A - b.A) <= eps && Math.Abs(a.B - b.B) <= eps && Math.Abs(a.C - b.C) <= eps && Math.Abs(a.D - b.D) <= eps;
    }

    private void FlushText()
    {
        if (pendingCodes.Count > 0 || pendingText.Count > 0)
        {
            pendingText.Add(([.. pendingCodes], 0));
            pendingCodes.Clear();
            if (pendingText.Count == 1)
            {
                content.ShowText(pendingText[0].Codes, hex: true);
            }
            else
            {
                content.ShowText(pendingText, hex: true);
            }

            pendingText.Clear();
        }
    }

    /// <summary>Ends the run of glyphs, when one is open.</summary>
    public void EndText()
    {
        if (!inText)
        {
            return;
        }

        FlushText();
        if (textMode != 0)
        {
            content.TextRenderMode(0);
        }

        content.EndText();
        inText = false;
        textFont = null;
    }

    private PdfName FontResource(PdfReference font)
    {
        if (!fontNames.TryGetValue(font, out string? name))
        {
            name = "F" + fontNames.Count.ToString(CultureInfo.InvariantCulture);
            fontNames[font] = name;
        }

        if (fonts[name] is null)
        {
            fonts[name] = font;
        }

        return PdfName.Get(name);
    }

    /// <summary>
    /// An image mask (<c>imagemask</c>): <paramref name="width"/> by <paramref name="height"/> one-bit samples, rows padded to
    /// whole bytes, painted in the fill colour where a sample is <paramref name="polarity"/> (1 when true), placed by
    /// <paramref name="imageToDevice"/> from the unit square, its first row at the top.
    /// </summary>
    public void ImageMask(PostScriptInterpreter interpreter, PsGraphicsState state, int width, int height, PsMatrix imageToDevice, byte[] data, bool polarity)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }

        EndText();
        if (capture is { } toGlyph)
        {
            imageToDevice = Snap(imageToDevice.Multiply(toGlyph));
        }

        if (!imageToDevice.IsFinite || imageToDevice.Determinant == 0)
        {
            return;
        }

        ApplyClip(state.Clip);
        if (!SetColor(interpreter, state, stroke: false))
        {
            return;
        }

        SetGraphicsState(state);
        content.Save();
        content.Transform(imageToDevice.A, imageToDevice.B, imageToDevice.C, imageToDevice.D, imageToDevice.E, imageToDevice.F);
        PdfArray decode = polarity ? [1, 0] : [0, 1];
        if (data.Length <= MaxInlineImage)
        {
            PdfDictionary parameters = new()
            {
                ["W"] = width,
                ["H"] = height,
                ["IM"] = true,
                ["D"] = decode,
            };
            content.InlineImage(new PdfInlineImage(parameters, data));
        }
        else
        {
            (int, int, bool, string) key = (width, height, polarity, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)));
            if (!imageMasks.TryGetValue(key, out (string Name, PdfReference Image) mask))
            {
                PdfStream image = new(new PdfDictionary
                {
                    ["Type"] = PdfName.Get("XObject"),
                    ["Subtype"] = PdfName.Get("Image"),
                    ["Width"] = width,
                    ["Height"] = height,
                    ["ImageMask"] = true,
                    ["Decode"] = decode,
                });
                image.SetDecodedBytes(data, compress: true);
                mask = ("Im" + (imageCount++).ToString(CultureInfo.InvariantCulture), ParentDocument.Objects.Add(image));
                imageMasks[key] = mask;
            }

            xObjects[mask.Name] = mask.Image;
            content.Draw(PdfName.Get(mask.Name));
        }

        content.Restore();
        marks = true;
        interpreter.Charge(data.Length / 64);
    }
}
