using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

using Egami;
using Egami.Drawing;
using Egami.Formats.Eps;
using Egami.Pixels;

using Egap.Pdf;

namespace Egap.Documents.Layout;

/// <summary>
/// Encapsulated PostScript pictures: the PostScript itself, run by Egap.Pdf's interpreter and drawn as vectors, else the
/// preview the file carries, else as much as the PostScript drew. Each picture's PostScript is run once, however many pages,
/// sizes and formats draw it, and within a budget, since documents come from anywhere.
/// </summary>
internal static class EpsPictures
{
    /// <summary>What one picture's program may do: real figures take a small part of it, and it passes in seconds.</summary>
    private const long MaxSteps = 50_000_000;

    /// <summary>The memory one picture's program may hold.</summary>
    private const long MaxMemory = 256L << 20;

    /// <summary>The pictures of one document that may pass a limit; after them its other pictures are not run, so many of them cannot add up.</summary>
    private const int MaxLimited = 3;

    /// <summary>The steps the programs of one document's pictures may run together; after them its other pictures are not run.</summary>
    private const long MaxTotalSteps = 1_000_000_000;

    /// <summary>The time one picture may take, for a machine far slower than the step budget reckons with.</summary>
    private static readonly TimeSpan MaxTime = TimeSpan.FromSeconds(30);

    private static readonly PdfRenderOptions Transparent = new() { Background = default };

    // Each file's outcome by the array that holds it and the part of the array it takes.
    private static readonly ConditionalWeakTable<byte[], Dictionary<(int Offset, int Length), EpsPicture>> Pictures = [];

    private static readonly ConditionalWeakTable<object, Budget> Budgets = [];

    /// <summary>Sets the steps the programs of <paramref name="owner"/>'s pictures may run together, for tests.</summary>
    internal static void Allow(object owner, long steps) => Budgets.GetOrCreateValue(owner).Allowance = steps;

    /// <summary>
    /// What shows the EPS file in <paramref name="bytes"/>. <paramref name="owner"/>, the document or deck it is in, shares one
    /// allowance of steps and of pictures that pass a limit; null for none.
    /// </summary>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static EpsPicture Get(ReadOnlyMemory<byte> bytes, object? owner, CancellationToken cancellationToken)
    {
        if (!MemoryMarshal.TryGetArray(bytes, out ArraySegment<byte> segment) || segment.Array is null)
        {
            segment = bytes.ToArray();
        }

        EpsPicture? picture;
        Dictionary<(int, int), EpsPicture> known = Pictures.GetOrCreateValue(segment.Array!);
        lock (known)
        {
            if (!known.TryGetValue((segment.Offset, segment.Count), out picture))
            {
                known[(segment.Offset, segment.Count)] = picture = new EpsPicture(segment);
            }
        }

        Budget? budget = owner is null ? null : Budgets.GetOrCreateValue(owner);
        lock (picture)
        {
            if (!picture.HasRun)
            {
                // Remembered with the owner, not the file: another document may still run it.
                if (budget is { Limited: >= MaxLimited })
                {
                    return budget.NotRun(picture, $"{MaxLimited} other EPS pictures passed a limit");
                }

                if (budget is not null && Interlocked.Read(ref budget.Steps) >= budget.Allowance)
                {
                    return budget.NotRun(picture, "the other EPS pictures ran as many steps as they may together");
                }

                Run(picture, cancellationToken);
                if (budget is not null)
                {
                    Interlocked.Add(ref budget.Steps, picture.Steps);
                    if (picture.PassedLimit)
                    {
                        Interlocked.Increment(ref budget.Limited);
                    }
                }
            }
        }

        return picture;
    }

    /// <summary>
    /// The size an EPS file gives its picture in points, from its bounding box comments; null when it has none.
    /// </summary>
    public static (double Width, double Height)? Size(ReadOnlyMemory<byte> bytes)
    {
        PostScriptInfo info = PostScriptInfo.Read(bytes);
        return (info.HiResBoundingBox ?? info.BoundingBox) is { } box ? (box.Width, box.Height) : null;
    }

    /// <summary>An EPS picture as a PNG: its PostScript's drawing at 150 dots per inch, at most 8192 pixels a side, else its preview.</summary>
    /// <exception cref="NotSupportedException">The PostScript drew nothing and the file has no preview.</exception>
    public static ImageData Png(ImageData image, object? owner)
    {
        EpsPicture picture = Get(image.Bytes, owner, PageDrawing.Cancellation);
        using MemoryStream png = new();
        if (picture.Page is { } pdf)
        {
            using Raster<Rgba8> raster = Rendered(pdf);
            raster.Save(png, Egami.Formats.Png.PngFormat.Info);
        }
        else
        {
            picture.SavePreview(png);
        }

        return new ImageData(png.ToArray(), "image/png");
    }

    /// <summary>What the PostScript drew, at 150 dots per inch.</summary>
    public static Raster<Rgba8> Rendered(PdfDocument pdf)
    {
        lock (pdf)
        {
            PdfPage page = pdf.Pages[0];
            double side = Math.Max(page.DisplayWidth, page.DisplayHeight) * 150 / 72;
            return page.Render(side is > 8192 or not > 0
                ? Transparent with { FitWidth = 8192, FitHeight = 8192 }
                : Transparent with { Dpi = 150 });
        }
    }

    private static void Run(EpsPicture picture, CancellationToken cancellationToken)
    {
        PdfDocument? pdf = null;
        try
        {
            using CancellationTokenSource timed = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timed.CancelAfter(MaxTime);
            PdfPostScriptOptions options = new() { MaxSteps = MaxSteps, MaxMemory = MaxMemory };
            pdf = PdfDocument.FromPostScript(Encapsulated(picture.Bytes), options, timed.Token);
            PdfWarning? stopped = pdf.Warnings.FirstOrDefault(w => w.Code is PdfWarningCode.PostScriptError or PdfWarningCode.PostScriptLimitReached);
            bool limited = stopped?.Code == PdfWarningCode.PostScriptLimitReached;
            string? reason = limited ? "its PostScript passed a limit" : stopped is not null ? "its PostScript stopped with an error" : null;

            // What a program drew before a limit stopped it can be millions of marks, slow to draw each time: the preview shows.
            if (limited || pdf.Pages.Count == 0 || Recorded(pdf, timed.Token) is not { } drawing)
            {
                picture.Finish(null, null, reason ?? "its PostScript drew nothing", limited, pdf.PostScriptSteps);
                pdf.Dispose();
                return;
            }

            picture.Finish(pdf, drawing, reason, limited, pdf.PostScriptSteps);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            pdf?.Dispose();
            picture.Finish(null, null, "its PostScript took too long", limited: true, MaxSteps);
        }
        catch (Exception e) when (PictureDrawers.IsDrawFailure(e) || e is PdfException)
        {
            pdf?.Dispose();
            picture.Finish(null, null, "its PostScript could not be drawn", limited: e is PdfLimitException, MaxSteps);
        }
        catch
        {
            pdf?.Dispose();
            throw;
        }
    }

    /// <summary>The first page as a drawing in points, or null when nothing in it shows.</summary>
    private static Egami.Drawing.Picture? Recorded(PdfDocument pdf, CancellationToken cancellationToken)
    {
        PdfPage page = pdf.Pages[0];
        if (!(page.DisplayWidth > 0 && page.DisplayHeight > 0))
        {
            return null;
        }

        Egami.Drawing.Picture drawing = page.ToPicture(Transparent, cancellationToken);

        // Marks outside the bounding box, or none at all, leave every pixel clear; a small raster is enough to tell.
        const int Side = 256;
        using Raster<Rgba8> small = Raster.Create(Side, Side, default(Rgba8));
        using (RasterCanvas<Rgba8> canvas = new(small))
        {
            canvas.Scale((float)(Side / page.DisplayWidth), (float)(Side / page.DisplayHeight));
            canvas.DrawPicture(drawing);
        }

        for (int y = 0; y < Side; y++)
        {
            foreach (Rgba8 pixel in small.Row(y))
            {
                if (pixel.A != 0)
                {
                    return drawing;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The file as Encapsulated PostScript: itself, or with an EPSF header in front when its first line does not say it is
    /// (many programs' files do not), so that it is cut to its bounding box as a picture is.
    /// </summary>
    private static ReadOnlyMemory<byte> Encapsulated(ReadOnlyMemory<byte> bytes)
    {
        PostScriptInfo info = PostScriptInfo.Read(bytes);
        if (info.IsEncapsulated || (info.HiResBoundingBox ?? info.BoundingBox) is not { } box)
        {
            return bytes;
        }

        string numbers = FormattableString.Invariant($"{box.Left} {box.Bottom} {box.Right} {box.Top}");
        byte[] header = Encoding.ASCII.GetBytes($"%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: {numbers}\n%%HiResBoundingBox: {numbers}\n%%EndComments\n");
        return (byte[])[.. header, .. bytes.Span];
    }

    private sealed class Budget
    {
        private readonly Dictionary<EpsPicture, EpsPicture> notRun = [];

        public int Limited;

        public long Steps;

        public long Allowance = MaxTotalSteps;

        /// <summary>The picture without its PostScript.</summary>
        public EpsPicture NotRun(EpsPicture picture, string why)
        {
            lock (notRun)
            {
                if (!notRun.TryGetValue(picture, out EpsPicture? shown))
                {
                    notRun[picture] = shown = new EpsPicture(picture.Bytes, why + ", so its PostScript was not run");
                }

                return shown;
            }
        }
    }
}

/// <summary>One EPS file as it is shown.</summary>
/// <param name="bytes">The file.</param>
internal sealed class EpsPicture(ReadOnlyMemory<byte> bytes)
{
    private PdfDocument? page;
    private Egami.Drawing.Picture? drawing;
    private Preview? preview;
    private bool triedPreview;

    /// <summary>A picture whose PostScript is not run, for <paramref name="reason"/>.</summary>
    public EpsPicture(ReadOnlyMemory<byte> bytes, string reason)
        : this(bytes)
    {
        Finish(null, null, reason, limited: false, steps: 0);
    }

    public ReadOnlyMemory<byte> Bytes => bytes;

    /// <summary>Whether the PostScript was run, or is not to be.</summary>
    public bool HasRun { get; private set; }

    /// <summary>Whether the PostScript was stopped by a limit.</summary>
    public bool PassedLimit { get; private set; }

    /// <summary>The steps the PostScript ran.</summary>
    public long Steps { get; private set; }

    /// <summary>Why the PostScript's drawing is not the whole picture, for a warning; null when it is.</summary>
    public string? Reason { get; private set; }

    /// <summary>Whether the file's preview is shown: the PostScript did not give the whole picture, and there is one.</summary>
    public bool ShowsPreview => Reason is not null && PreviewImage is not null;

    /// <summary>Whether anything shows the picture.</summary>
    public bool Draws => drawing is not null || PreviewImage is not null;

    /// <summary>The PDF whose first page is the PostScript's drawing, when that is what is shown; lock it to use it.</summary>
    public PdfDocument? Page => ShowsPreview ? null : page;

    private Preview? PreviewImage
    {
        get
        {
            lock (this)
            {
                if (!triedPreview)
                {
                    preview = Load(bytes);
                    triedPreview = true;
                }

                return preview;
            }
        }
    }

    public void Finish(PdfDocument? pdf, Egami.Drawing.Picture? recorded, string? reason, bool limited, long steps)
    {
        Steps = steps;
        (page, drawing, Reason, PassedLimit, HasRun) = (pdf, recorded, reason, limited, true);
    }

    /// <summary>Draws the picture over <paramref name="rect"/> on any canvas; throws when nothing shows it.</summary>
    /// <exception cref="NotSupportedException">The PostScript drew nothing and the file has no preview.</exception>
    public void Draw(Canvas canvas, RectF rect)
    {
        if (Page is { } pdf)
        {
            (double width, double height) = (pdf.Pages[0].DisplayWidth, pdf.Pages[0].DisplayHeight);
            System.Numerics.Matrix3x2 place = System.Numerics.Matrix3x2.CreateScale((float)(rect.Width / width), (float)(rect.Height / height))
                * System.Numerics.Matrix3x2.CreateTranslation(rect.X, rect.Y);
            canvas.DrawPicture(drawing!, place);
            return;
        }

        switch (PreviewImage)
        {
            case { Metafile: { } metafile }:
                metafile.Draw(canvas, rect);
                break;
            case { Image: { } image }:
                canvas.DrawImage(image, rect);
                break;
            default:
                throw new NotSupportedException($"The EPS picture is not drawn: {Reason}, and it has no preview.");
        }
    }

    /// <summary>Writes the preview as a PNG: an image as it is, a metafile at its own size.</summary>
    /// <exception cref="NotSupportedException">There is no preview.</exception>
    public void SavePreview(Stream png)
    {
        if (PreviewImage is null)
        {
            throw new NotSupportedException($"The EPS picture is not drawn: {Reason}, and it has no preview.");
        }

        // Egami loads the preview, a metafile through Egami.Metafiles.
        using Raster raster = Raster.Load(bytes, Imaging.Context);
        raster.Save(png, Egami.Formats.Png.PngFormat.Info);
    }

    /// <summary>
    /// The best preview the file has (Egami's <see cref="EpsFile"/>): Photoshop's full image, else the TIFF preview, else the
    /// Windows metafile preview, drawn as vectors, else the EPSI bitmap; null when it has none or is not EPS.
    /// </summary>
    private static Preview? Load(ReadOnlyMemory<byte> bytes)
    {
        try
        {
            EpsFile file = EpsFile.Load(bytes);
            return file.Preview switch
            {
                EpsPreviewKind.Wmf => new Preview(Egami.Metafiles.Metafile.Load(file.WmfPreview), null),
                EpsPreviewKind.None => null,

                // Egami's EPS reader loads the Photoshop image, TIFF or EPSI preview, in that order.
                _ => new Preview(null, EncodedImage.Load(bytes, Imaging.Context)),
            };
        }
        catch (Exception e) when (PictureDrawers.IsDrawFailure(e))
        {
            return null;
        }
    }

    /// <summary>A decoded preview: a metafile drawn as vectors or an image.</summary>
    private sealed record Preview(Egami.Metafiles.Metafile? Metafile, EncodedImage? Image);
}
