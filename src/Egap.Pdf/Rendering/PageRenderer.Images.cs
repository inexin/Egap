using System.Numerics;

using Egami;
using Egami.Drawing;
using Egami.Operations;
using Egami.Pixels;

using Egap.Pdf.Images;

using BlendMode = Egami.Operations.BlendMode;

namespace Egap.Pdf.Rendering;

/// <summary>
/// Images (8.9): XObjects and inline images decode through Phase 3's decoder (colour spaces, decode arrays, soft, explicit
/// and colour key masks) and fill the unit square of user space. A stencil mask paints the fill colour through its mask with
/// <see cref="Canvas.DrawImageMask"/>. JPEG and JPEG 2000 images drawn small decode at a reduced size, and decoded images
/// are cached on the document under a budget (design Q14).
/// </summary>
internal sealed partial class PageRenderer
{
    /// <summary>Image space has its first row at the top of the unit square: y runs down from 1 to 0.</summary>
    private static readonly PdfMatrix ImageSpace = new(1, 0, 0, -1, 0, 1);

    protected override void OnImage(PdfStream? image, PdfInlineImage? inlineImage, PdfName? name)
    {
        PdfGraphicsState state = State;
        if (image is not null && !Visible(image.Dictionary.Get<PdfDictionary>("OC")))
        {
            return;
        }

        PdfImage source = image is not null ? new PdfImage(image, Resources) : new PdfImage(inlineImage!, Resources, ReadOptions);
        if ((long)source.Width * source.Height > settings.MaxImagePixels)
        {
            Warn(PdfWarningCode.MalformedContent, $"The image {(name is null ? "inline" : "/" + name.Value)} has {(long)source.Width * source.Height:N0} pixels, past the limit of {settings.MaxImagePixels:N0}; it was left out.");
            return;
        }

        if (Device(state.Matrix) is not Matrix3x2 device)
        {
            return;
        }

        // An image in a colourant that marks nothing (None) is not painted (8.6.6.4).
        if (!source.IsStencilMask && source.ColorSpace is PdfObject space && colors.Space(space, Resources, ColorContext.IntentOf(state.RenderingIntent))?.PaintsNothing == true)
        {
            return;
        }

        // How large the unit square is on the device, for the reduction and the sampling.
        float wide = new Vector2(device.M11, device.M12).Length(), high = new Vector2(device.M21, device.M22).Length();
        // A pattern cell is recorded once for every scale it is replayed at, so its images are decoded whole.
        int reduction = recording ? 1 : Reduction(source, wide, high);

        // The image's own /Intent, else the graphics state's (8.6.5.8).
        PdfImageOptions options = new()
        {
            KeepFinerMasks = true,
            MinimumSize = reduction == 1 ? null : new Size((source.Width + reduction - 1) / reduction, (source.Height + reduction - 1) / reduction),
            Colors = colors.Context.WithIntent(ColorContext.IntentOf(source.Intent ?? state.RenderingIntent)),
            PixelLimit = settings.MaxImagePixels,
        };
        ColorUse use = source.IsStencilMask ? default
            : new ColorUse(colors, ColorContext.IntentOf(source.Intent ?? state.RenderingIntent), ColorUse.NamedSpace(source.ColorSpace, Resources));

        if (!source.IsStencilMask && DrawInkImage(source, options, use, state, name, image, reduction))
        {
            return;
        }

        Raster raster;
        try
        {
            raster = image is not null
                ? cache.Images.GetOrDecode(image, reduction, use, settings.ImageCacheLimit, () => source.ToRaster(options))
                : source.ToRaster(options);
        }
        catch (PdfException e) when (e is not PdfLimitException)
        {
            Warn(PdfWarningCode.MalformedContent, $"The image {(name is null ? "inline" : "/" + name.Value)} could not be drawn: {e.Message}");
            return;
        }

        // A cached raster may have been decoded by a render with a larger limit.
        if ((long)raster.Width * raster.Height > settings.MaxImagePixels)
        {
            Warn(PdfWarningCode.MalformedContent, $"The image {(name is null ? "inline" : "/" + name.Value)} has more pixels than the limit of {settings.MaxImagePixels:N0}; it was left out.");
            return;
        }

        if (Begin(state, 0, ImageSpace * state.Matrix) is not int restore)
        {
            return;
        }

        bool interpolate = source.Interpolate || wide < raster.Width || high < raster.Height;
        SamplingOptions sampling = new() { Filter = !settings.AntialiasImages ? ResampleFilter.Nearest : interpolate ? ResampleFilter.Bilinear : ResampleFilter.Nearest };
        RectF unit = new(0, 0, 1, 1);
        if (source.IsStencilMask)
        {
            if (ColorPaint(state.FillColor, state.FillAlpha, ImageSpace * state.Matrix) is Paint paint)
            {
                canvas.DrawImageMask(raster, unit, paint with { Antialias = settings.AntialiasImages }, sampling);
            }

            End(restore);
            return;
        }

        BlendMode blend = BlendModeOf(state.BlendMode);
        Overprint overprint = OverprintOf(fill: true, null, null);
        Raster mapped = plates is null && Transfer is TransferTable transfer ? transfer.Apply(raster) : raster;
        try
        {
            canvas.DrawImage(mapped, unit, sampling, state.FillAlpha < 1 || blend != BlendMode.SourceOver || overprint != Overprint.Off
                ? new SolidPaint(new RgbaF32(1, 1, 1, 1)) { Opacity = (float)state.FillAlpha, BlendMode = blend, Overprint = overprint } : null);
        }
        finally
        {
            // A canvas that records keeps the image and draws it later.
            if (!ReferenceEquals(mapped, raster) && PdfPage.DrawsAtOnce(canvas))
            {
                mapped.Dispose();
            }
        }

        End(restore);
    }

    /// <summary>
    /// The power of two a JPEG or JPEG 2000 image may be reduced by and still have a pixel for each device pixel; 1 for other
    /// images, which the canvas resamples (design Q14).
    /// </summary>
    private static int Reduction(PdfImage image, float wide, float high)
    {
        if (image.ImageCodec?.Value is not ("DCTDecode" or "JPXDecode") || image.Width <= 0 || image.Height <= 0)
        {
            return 1;
        }

        int reduction = 1;
        while (reduction < 8 && image.Width / (reduction * 2f) >= wide && image.Height / (reduction * 2f) >= high)
        {
            reduction *= 2;
        }

        return reduction;
    }
}
