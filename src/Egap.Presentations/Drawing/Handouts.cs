using System.Numerics;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Fonts.Shaping;
using Egami.Pixels;

using Egap.Documents;
using Egap.Presentations.Pptx;

namespace Egap.Presentations.Drawing;

/// <summary>
/// Handout pages as PowerPoint prints them: the handout master (the file's, or PowerPoint's standard one) with the page's
/// number in its fields, and the slides in a grid of 1, 2, 3, 4, 6 or 9, each on white with its number under it; three to
/// a page get lines for notes beside them. The grid was measured on PowerPoint's PDFs of a 7.5 by 10 inch page and scales
/// with the page.
/// </summary>
internal static class Handouts
{
    // The grid on a 540 by 720 point page: the cells' left edges, their tops, and the cell width and height.
    private static readonly float[] Rows3 = [72f, 280.8f, 489.6f];
    private static readonly float[] Rows2 = [72f, 385.08f];
    private static readonly Rgba8 LabelColor = new(0x26, 0x26, 0x26, 255);

    /// <summary>The slides a handout shows: all of them, or those not hidden.</summary>
    public static List<Slide> Slides(Presentation presentation, bool includeHidden) =>
        [.. presentation.Slides.Where(s => includeHidden || !s.Hidden)];

    /// <summary>The number of handout pages for <paramref name="count"/> slides at <paramref name="perPage"/> a page; at least one.</summary>
    public static int PageCount(int count, int perPage) => Math.Max(1, (count + perPage - 1) / perPage);

    /// <summary>Checks a slides-per-page count is one PowerPoint prints.</summary>
    public static void CheckPerPage(int perPage, string parameter)
    {
        if (perPage is not (1 or 2 or 3 or 4 or 6 or 9))
        {
            throw new ArgumentOutOfRangeException(parameter, perPage, "A handout shows 1, 2, 3, 4, 6 or 9 slides to a page.");
        }
    }

    /// <summary>The cells of a page, in the order slides fill them (across, then down), in points on a 540 by 720 page.</summary>
    public static RectF[] Cells(int perPage)
    {
        const float Left = 37.8f, Right = 280.8f, Wide = 464.4f, Half = 221.28f;
        return perPage switch
        {
            1 => [new(Left, 72, Wide, 576)],
            2 => [.. Rows2.Select(y => new RectF(Left, y, Wide, 262.8f))],
            3 => [.. Rows3.Select(y => new RectF(Left, y, Half, 158.4f))],
            4 => [.. Rows2.SelectMany(y => new[] { new RectF(Left, y, Half, 262.8f), new RectF(Right, y, Half, 262.8f) })],
            6 => [.. Rows3.SelectMany(y => new[] { new RectF(Left, y, Half, 158.4f), new RectF(Right, y, Half, 158.4f) })],
            _ => [.. Rows3.SelectMany(y => new[] { new RectF(37.8f, y, 140.28f, 158.4f), new RectF(199.8f, y, 140.28f, 158.4f), new RectF(361.8f, y, 140.28f, 158.4f) })],
        };
    }

    /// <summary>
    /// Where a slide of <paramref name="width"/> by <paramref name="height"/> points goes in <paramref name="cell"/>: as large
    /// as fits and centred, except that PowerPoint prints at exactly half size when the fit comes between about 0.45 and 0.6,
    /// even where that runs past the cell.
    /// </summary>
    public static RectF Place(RectF cell, double width, double height)
    {
        double scale = Math.Min(cell.Width / Math.Max(width, 1e-6), cell.Height / Math.Max(height, 1e-6));
        if (scale is >= 0.45 and <= 0.6)
        {
            scale = 0.5;
        }

        float w = (float)(width * scale), h = (float)(height * scale);
        return new RectF(cell.X + ((cell.Width - w) / 2), cell.Y + ((cell.Height - h) / 2), w, h);
    }

    /// <summary>Draws handout page <paramref name="index"/> (from zero) onto <paramref name="canvas"/>, one unit to the point.</summary>
    public static void Draw(Presentation presentation, Canvas canvas, int index, IReadOnlyList<Slide> slides, int perPage, SlideRenderOptions options)
    {
        SlideSize page = presentation.NotesSize;
        float sx = (float)(page.WidthPoints / 540), sy = (float)(page.HeightPoints / 720);
        HandoutMaster master = presentation.HandoutMaster ?? Standard(presentation);
        new SlideRenderer(master, canvas, options.With(options.Observer, pageNumber: index + 1)).Draw();

        RectF[] cells = Cells(perPage);
        SlideFonts fonts = presentation.RenderCache.Fonts(options.Fonts);
        string family = presentation.SlideMasters.Count > 0 && presentation.SlideMasters[0].Theme?.GetFont(ThemeFont.MinorLatin) is { Length: > 0 } minor ? minor : "Calibri";
        Font label = new(fonts.Provider.Resolve(family, FontStyle.Normal).Typeface, 9.96f);
        int first = (int)(PptxNames.Long(presentation.Main.Root, "firstSlideNum") ?? 1);
        for (int i = 0; i < perPage && (index * perPage) + i < slides.Count; i++)
        {
            Slide slide = slides[(index * perPage) + i];
            RectF cell = cells[i];
            cell = new RectF(cell.X * sx, cell.Y * sy, cell.Width * sx, cell.Height * sy);
            (double width, double height) = slide.SizePoints;
            RectF area = Place(cell, width, height);
            options.Observer?.BeginSlideImage(slide);
            try
            {
                SlideRenderer.DrawSlide(canvas, slide, area, options);
            }
            finally
            {
                options.Observer?.End();
            }

            options.Observer?.BeginDecoration();
            try
            {
                Label(canvas, label, (first + presentation.Slides.IndexOf(slide)).ToString(System.Globalization.CultureInfo.InvariantCulture), new Vector2(area.X, area.Bottom + 13f));
                if (perPage == 3)
                {
                    Stroke stroke = new(0.96f) { Join = LineJoin.Round };
                    float left = area.X + (243f * sx);
                    for (int k = 1; k <= 7; k++)
                    {
                        float y = area.Y + (area.Height * k / 7);
                        canvas.DrawLine(new Vector2(left, y), new Vector2(left + area.Width, y), stroke, new Rgba8(0, 0, 0, 255));
                    }
                }
            }
            finally
            {
                options.Observer?.End();
            }
        }
    }

    /// <summary>PowerPoint's standard handout master, for a presentation without one: kept apart from the package.</summary>
    public static HandoutMaster Standard(Presentation presentation)
    {
        PackagePart part = new("/ppt/handoutMasters/handoutMaster1.xml", "application/vnd.openxmlformats-officedocument.presentationml.handoutMaster+xml", []);
        part.Xml = XmlPart.Create(part, DefaultTemplate.HandoutMaster(), new Dictionary<string, string>());
        return new HandoutMaster(presentation, part.Xml);
    }

    private static void Label(Canvas canvas, Font font, string text, Vector2 pen)
    {
        ShapedText shaped = TextShaper.Shape(text, font);
        foreach (ShapedRun run in shaped.Lines[0].Runs)
        {
            canvas.DrawGlyphRun(run.ToGlyphRun(pen, text), Vector2.Zero, LabelColor);
            pen.X += run.Advance;
        }
    }
}
