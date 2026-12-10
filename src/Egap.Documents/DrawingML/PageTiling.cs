using System.Numerics;

using Egami;
using Egami.Drawing;
using Egami.Operations;
using Egami.Pixels;

using Egap.Documents.Layout;

namespace Egap.Documents.DrawingML;

/// <summary>
/// A page fill effect laid as Word's PDF export lays it: in tiles from the page's top left corner, whatever the page's size,
/// instead of one fill stretched over the page as Word shows it on screen. Measured on Word's own PDFs.
/// </summary>
/// <remarks>
/// Word's PDF mixes a gradient's colours with a gamma of 2.2 along a bell-shaped curve. A linear gradient repeats in a wave
/// whose period comes from a 122.88 by 92.16 point box measured along the gradient's axis; a radial (rectangular) gradient is
/// a 164 by 123 pixel picture of 123 by 92.28 points; a framed picture is the picture at 0.12 points a pixel, every third
/// pixel kept.
/// </remarks>
internal abstract class PageTiling
{
    private Paint? paint;
    private bool made;

    /// <summary>The paint that fills a page whose top left corner is <paramref name="origin"/>, or null to draw the fill as before.</summary>
    public Paint? Paint(Vector2 origin, Func<string, byte[]?> image)
    {
        if (!made)
        {
            lock (this)
            {
                if (!made)
                {
                    paint = Make(image);
                    made = true;
                }
            }
        }

        return paint switch
        {
            ImagePaint tile => new ImagePaint(tile.Image, tile.TileX, tile.TileY, tile.Sampling) { LocalMatrix = tile.LocalMatrix * Matrix3x2.CreateTranslation(origin) },
            LinearGradient wave => new LinearGradient(wave.Start + origin, wave.End + origin, [.. wave.Stops]) { Tile = wave.Tile },
            _ => null,
        };
    }

    /// <summary>The paint for a page whose top left corner is at the origin.</summary>
    protected abstract Paint? Make(Func<string, byte[]?> image);

    /// <summary>
    /// Word's easing between two colours, from 0 at 0 to 1 at 1: the normal distribution's cumulative curve with a standard
    /// deviation of 0.247 about the middle, stretched to reach 0 and 1 at the ends (a bell-shaped blend).
    /// </summary>
    protected static double Ease(double t)
    {
        const double Sigma = 0.247;
        double low = Cumulative(-0.5 / Sigma);
        return (Cumulative((Math.Clamp(t, 0, 1) - 0.5) / Sigma) - low) / (1 - (2 * low));
    }

    /// <summary><paramref name="a"/> and <paramref name="b"/> mixed with a gamma of 2.2, as Word mixes them, <paramref name="t"/> of the way to <paramref name="b"/>.</summary>
    protected static Rgba8 Mix(Rgba8 a, Rgba8 b, double t)
    {
        const double Gamma = 2.2;
        return new Rgba8(Channel(a.R, b.R), Channel(a.G, b.G), Channel(a.B, b.B), (byte)Math.Round(a.A + ((b.A - a.A) * t)));

        byte Channel(byte x, byte y)
        {
            double from = Math.Pow(x / 255.0, Gamma), to = Math.Pow(y / 255.0, Gamma);
            return (byte)Math.Clamp(Math.Round(Math.Pow(from + ((to - from) * t), 1 / Gamma) * 255), 0, 255);
        }
    }

    // The standard normal distribution's cumulative function, from the error function (Abramowitz and Stegun 7.1.26).
    private static double Cumulative(double z)
    {
        double x = Math.Abs(z) / Math.Sqrt(2);
        double k = 1 / (1 + (0.3275911 * x));
        double poly = ((((((((1.061405429 * k) - 1.453152027) * k) + 1.421413741) * k) - 0.284496736) * k) + 0.254829592) * k;
        double erf = 1 - (poly * Math.Exp(-x * x));
        return z >= 0 ? (1 + erf) / 2 : (1 - erf) / 2;
    }

    /// <summary>
    /// A linear gradient (VML <c>gradient</c>) of two colours: a wave across the page, laid out as Word's PDF lays it out.
    /// <paramref name="angle"/> is VML's, counterclockwise from a vector pointing up, and <paramref name="focus"/> is VML's, a
    /// fraction from -1 to 1. Word repeats a box of 122.88 by 92.16 points from the page's top left corner. Across an upright or
    /// level box one period is the box: the second colour at its edge, the first in its middle (the reverse at a focus of 50 or
    /// 100 %). At any other angle the gradient runs across the box from the corner it points to, the second colour there, and
    /// turns back in the next box, so one period is two boxes; a focus of 50 % turns it back in the box's middle instead, the
    /// second colour there. A negative angle swaps the colours, and a negative angle that is an odd multiple of 45° also halves the
    /// period, as Word draws them.
    /// </summary>
    internal sealed class Linear(Rgba8 color, Rgba8 color2, double angle, double focus) : PageTiling
    {
        private const int Steps = 64;

        protected override Paint? Make(Func<string, byte[]?> image)
        {
            bool mirrored = Math.Abs(focus) is > 0 and < 1;
            double turned = ((angle % 360) + 360) % 360;
            double radians = turned * Math.PI / 180;
            Vector2 axis = new((float)-Math.Sin(radians), (float)-Math.Cos(radians));
            if (Math.Abs(axis.X) < 1e-6f)
            {
                axis.X = 0;
            }

            if (Math.Abs(axis.Y) < 1e-6f)
            {
                axis.Y = 0;
            }

            GradientStop[] stops = new GradientStop[Steps + 1];
            Vector2 along;
            if (axis.X == 0 || axis.Y == 0)
            {
                // One period is the box's extent along the axis.
                (float boxWidth, float boxHeight) = Box(mirrored, false);
                along = new Vector2(axis.X == 0 ? 0 : boxWidth, axis.Y == 0 ? 0 : boxHeight);
                bool secondAtEdge = focus <= 0;
                Fill(0, secondAtEdge);
            }
            else
            {
                bool halved = angle < 0 && turned % 90 is > 44.5 and < 45.5;
                (float boxWidth, float boxHeight) = Box(mirrored && !halved, !halved);

                // Positions along the box's stretched axis, from the page's top left corner.
                Vector2 normal = Vector2.Normalize(new Vector2(axis.X / boxWidth, axis.Y / boxHeight));
                Span<float> corners = [0, normal.X * boxWidth, normal.Y * boxHeight, (normal.X * boxWidth) + (normal.Y * boxHeight)];
                float low = Math.Min(Math.Min(corners[0], corners[1]), Math.Min(corners[2], corners[3]));
                float high = Math.Max(Math.Max(corners[0], corners[1]), Math.Max(corners[2], corners[3]));
                float box = high - low;
                float period = mirrored ? box : 2 * box;

                // The second colour sits on the box corner the axis points to, or on the box's middle when it turns back.
                float corner = ((axis.X > 0 ? boxWidth : 0) * normal.X) + ((axis.Y > 0 ? boxHeight : 0) * normal.Y);
                float second = mirrored ? (low + high) / 2 : corner;
                bool swap = (angle < 0) != (focus >= 1 || focus is < 0 and > -1);
                if (halved)
                {
                    period /= 2;
                    second /= 2;
                }

                along = normal * period;
                Fill(second / period, !swap);
            }

            return new LinearGradient(Vector2.Zero, along, stops) { Tile = TileMode.Repeat };

            // Word's box is 122.88 by 92.16 points; the periods it writes come out a little longer, longer still for a gradient
            // that turns back and for a slanted one that runs across two boxes (measured to a hundredth of a point).
            static (float Width, float Height) Box(bool mirrored, bool slanted) =>
                mirrored ? (123.04f, 92.30f) : slanted ? (123.08f, 92.32f) : (122.928f, 92.178f);

            void Fill(double phase, bool secondAtPhase)
            {
                for (int k = 0; k <= Steps; k++)
                {
                    double u = (double)k / Steps;
                    // The second colour at the phase, the first half a period on, with Word's easing between them.
                    double v = (((u - phase) % 1) + 1) % 1;
                    double toSecond = 1 - Ease(1 - Math.Abs((2 * v) - 1));
                    stops[k] = new GradientStop((float)u, Mix(color, color2, secondAtPhase ? toSecond : 1 - toSecond));
                }
            }
        }
    }

    /// <summary>
    /// A radial gradient (VML <c>gradientRadial</c>): a rectangle gradient out from the focus rectangle (fractions of the tile)
    /// to the tile's edges, the second colour at <paramref name="focus"/> of the way in from the edges (0 at the focus, 1 at the
    /// edges, 0.5 halfway with the first colour at both ends; a negative focus swaps the colours).
    /// </summary>
    internal sealed class Radial(Rgba8 color, Rgba8 color2, double focus, double x, double y, double width, double height) : PageTiling
    {
        private const int Width = 164, Height = 123;
        private const float ScaleX = 0.75f, ScaleY = 0.75024f;

        protected override Paint? Make(Func<string, byte[]?> image)
        {
            Raster<Rgba8> tile = Raster.Create<Rgba8>(Width, Height);
            double at = 1 - Math.Abs(focus);
            for (int j = 0; j < Height; j++)
            {
                Span<Rgba8> row = tile.Row(j);
                double sy = Inward((double)j / Height, y, height);
                for (int i = 0; i < Width; i++)
                {
                    double s = Math.Min(Inward((double)i / Width, x, width), sy);
                    double toSecond = at >= 1 ? Ease(s) : at <= 0 ? Ease(1 - s) : s <= at ? Ease(s / at) : Ease((1 - s) / (1 - at));
                    row[i] = Mix(color, color2, focus < 0 ? 1 - toSecond : toSecond);
                }
            }

            return new ImagePaint(tile, TileMode.Repeat, TileMode.Repeat, new SamplingOptions { Filter = ResampleFilter.Nearest })
            {
                LocalMatrix = Matrix3x2.CreateScale(ScaleX, ScaleY),
            };
        }

        // How far in from the edge toward the focus band [from, from + size] a point is: 0 at the edge, 1 in the band.
        private static double Inward(double p, double from, double size) =>
            p < from ? (from <= 0 ? 1 : p / from)
            : p > from + size ? (from + size >= 1 ? 1 : (1 - p) / (1 - from - size))
            : 1;
    }

    /// <summary>A framed picture (VML <c>frame</c>): the picture at 0.12 points a pixel, every third pixel kept, repeated.</summary>
    internal sealed class Frame(string id) : PageTiling
    {
        private const float PointsPerPixel = 0.12f;
        private const int Keep = 3;

        protected override Paint? Make(Func<string, byte[]?> image)
        {
            if (image(id) is not { } data)
            {
                return null;
            }

            Raster<Rgba8> source;
            try
            {
                source = Raster.Load<Rgba8>(data, Imaging.Context);
            }
            catch (Exception e) when (PictureDrawers.IsDrawFailure(e))
            {
                return null;
            }

            using (source)
            {
                int width = Math.Max(1, source.Width / Keep), height = Math.Max(1, source.Height / Keep);
                Raster<Rgba8> tile = Raster.Create<Rgba8>(width, height);
                for (int j = 0; j < height; j++)
                {
                    ReadOnlySpan<Rgba8> from = source.Row(Math.Min(j * Keep, source.Height - 1));
                    Span<Rgba8> to = tile.Row(j);
                    for (int i = 0; i < width; i++)
                    {
                        to[i] = from[Math.Min(i * Keep, source.Width - 1)];
                    }
                }

                return new ImagePaint(tile, TileMode.Repeat, TileMode.Repeat, new SamplingOptions { Filter = ResampleFilter.Nearest })
                {
                    LocalMatrix = Matrix3x2.CreateScale(source.Width * PointsPerPixel / width, source.Height * PointsPerPixel / height),
                };
            }
        }
    }
}
