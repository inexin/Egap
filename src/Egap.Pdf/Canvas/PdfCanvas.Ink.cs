using Egap.Pdf.Images;

namespace Egap.Pdf;

/// <summary>A colour as components of a PDF colour space: a name such as DeviceCMYK, or a reference to the space's array.</summary>
internal sealed record PdfInk(PdfObject Space, double[] Components);

/// <summary>A gradient's colours in a PDF colour space: one set of components for each of the gradient's stops.</summary>
internal sealed record PdfGradientInk(PdfObject Space, double[][] Stops);

/// <summary>
/// Colours in a space of the caller's own: what a converter keeps as its source wrote it, such as CMYK, a spot ink or an
/// ICC profile's components. The paint still gives the alpha, and stands in wherever the colour cannot be written.
/// </summary>
public sealed partial class PdfCanvas
{
    /// <summary>The colour solid paints are written in from now on, in place of their own; <see langword="null"/> for their own.</summary>
    internal PdfInk? Ink { get; set; }

    /// <summary>The colours gradients are written in from now on, in place of their stops' own; <see langword="null"/> for their own.</summary>
    internal PdfGradientInk? GradientInk { get; set; }

    /// <summary>
    /// Places an image XObject the caller wrote itself, filling <paramref name="destination"/>. The size is the one the whole
    /// picture is placed by: its pixels, or 1 by 1.
    /// </summary>
    internal void DrawImageObject(PdfReference xObject, int width, int height, Egami.Drawing.RectF destination, float opacity)
    {
        PlaceImage(xObject, width, height, new Egami.Drawing.RectF(0, 0, width, height), destination, new Egami.Drawing.SolidPaint(new Egami.Pixels.RgbaF32(1, 1, 1, 1)) { Opacity = opacity });
    }

    /// <summary>A rectangle of the canvas's device space as the page has it, in default user space.</summary>
    internal PdfRectangle ToPage(Egami.Drawing.RectF device) => baseMatrix.Transform(new PdfRectangle(device.Left, device.Top, device.Right, device.Bottom));

    /// <summary>Sets the fill or stroke colour to <see cref="Ink"/>.</summary>
    private void WriteInk(PdfInk ink, bool stroke)
    {
        PdfName space = ink.Space as PdfName ?? AddResource("ColorSpace", ink.Space);
        content.ColorSpace(space, stroke).Color(ink.Components, stroke: stroke);
    }
}
