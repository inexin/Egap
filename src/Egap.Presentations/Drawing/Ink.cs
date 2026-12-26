using System.Globalization;
using System.Numerics;
using System.Xml.Linq;

using Egami.Drawing;
using Egami.Pixels;

using Path = Egami.Drawing.Path;

namespace Egap.Presentations.Drawing;

/// <summary>
/// Ink strokes from an InkML part (W3C Ink Markup Language 1.0, the format PowerPoint keeps ink in): each trace's points, written
/// plainly or as first or second differences, with its brush's colour, width, transparency, tip and raster operation.
/// </summary>
internal static class Ink
{
    private static readonly XNamespace InkMl = "http://www.w3.org/2003/InkML";
    private static readonly XNamespace Xml = XNamespace.Xml;

    /// <summary>One stroke: its points in centimetres and its brush.</summary>
    private sealed record Trace(List<Vector2> Points, Brush Brush);

    /// <summary>Where a trace format's X and Y channels stand, and their units per centimetre.</summary>
    private sealed record Format(int X, int Y, float PerCmX, float PerCmY);

    private sealed record Brush(Rgba8 Color, float Width, float Height, bool Rectangle, bool Highlighter);

    /// <summary>Draws the strokes of <paramref name="ink"/> (an <c>inkml:ink</c> root) with their bounds fitted to <paramref name="rect"/>.</summary>
    public static void Draw(Canvas canvas, XElement ink, RectF rect)
    {
        List<Trace> traces = Read(ink);
        if (traces.Count == 0)
        {
            return;
        }

        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        foreach (Trace trace in traces)
        {
            foreach (Vector2 p in trace.Points)
            {
                minX = Math.Min(minX, p.X);
                minY = Math.Min(minY, p.Y);
                maxX = Math.Max(maxX, p.X);
                maxY = Math.Max(maxY, p.Y);
            }
        }

        // Centimetres to points, then stretched where the frame was resized: the strokes' bounds are the frame.
        const float PointsPerCm = 72 / 2.54f;
        float naturalWidth = (maxX - minX) * PointsPerCm, naturalHeight = (maxY - minY) * PointsPerCm;
        float sx = naturalWidth > 0.5f && rect.Width > 0 ? rect.Width / naturalWidth * PointsPerCm : PointsPerCm;
        float sy = naturalHeight > 0.5f && rect.Height > 0 ? rect.Height / naturalHeight * PointsPerCm : PointsPerCm;
        float scale = (sx + sy) / 2;
        // A stroke with no extent across or down (a straight line) sits in the middle of the frame that way.
        float x0 = naturalWidth > 0.5f ? rect.X : rect.X + (rect.Width / 2) - ((maxX - minX) * sx / 2);
        float y0 = naturalHeight > 0.5f ? rect.Y : rect.Y + (rect.Height / 2) - ((maxY - minY) * sy / 2);
        Vector2 Map(Vector2 p) => new(x0 + ((p.X - minX) * sx), y0 + ((p.Y - minY) * sy));

        foreach (Trace trace in traces)
        {
            Brush brush = trace.Brush;
            PathBuilder builder = new();
            builder.MoveTo(Map(trace.Points[0]));
            for (int i = 1; i < trace.Points.Count; i++)
            {
                builder.LineTo(Map(trace.Points[i]));
            }

            if (trace.Points.Count == 1)
            {
                builder.LineTo(Map(trace.Points[0]) + new Vector2(0.01f, 0));
            }

            Stroke stroke = new(Math.Max(0.1f, brush.Width * scale))
            {
                Cap = brush.Rectangle ? LineCap.Square : LineCap.Round,
                Join = brush.Rectangle ? LineJoin.Miter : LineJoin.Round,
            };
            // A highlighter (raster operation maskPen) lets what is under it show through, as PowerPoint draws it at half strength.
            Paint paint = new SolidPaint(RgbaF32.FromRgba8(brush.Color)) { Opacity = brush.Highlighter ? 0.5f : 1 };
            canvas.StrokePath(builder.ToPath(), stroke, paint);
        }
    }

    private static List<Trace> Read(XElement ink)
    {
        Dictionary<string, Brush> brushes = [];
        Dictionary<string, Format> contexts = [];
        foreach (XElement brush in ink.Descendants(InkMl + "brush"))
        {
            if ((string?)brush.Attribute(Xml + "id") is { } id)
            {
                brushes[id] = BrushOf(brush);
            }
        }

        foreach (XElement context in ink.Descendants(InkMl + "context"))
        {
            if ((string?)context.Attribute(Xml + "id") is { } id && context.Descendants(InkMl + "traceFormat").FirstOrDefault() is { } format)
            {
                // Only where X and Y stand among the channels matters, however many there are.
                int index = 0, atX = -1, atY = -1;
                foreach (XElement channel in format.Elements(InkMl + "channel"))
                {
                    string? name = (string?)channel.Attribute("name");
                    atX = atX < 0 && name == "X" ? index : atX;
                    atY = atY < 0 && name == "Y" ? index : atY;
                    index++;
                }

                contexts[id] = new Format(atX, atY, PerCm(context, "X"), PerCm(context, "Y"));
            }
        }

        Brush fallback = new(new Rgba8(0, 0, 0, 255), 0.053f, 0.053f, false, false);
        List<Trace> traces = [];
        foreach (XElement trace in ink.Descendants(InkMl + "trace"))
        {
            string? brushRef = Ref(trace, "brushRef") ?? trace.Ancestors(InkMl + "traceGroup").Select(g => Ref(g, "brushRef")).FirstOrDefault(r => r is not null);
            Format format = Ref(trace, "contextRef") is { } contextRef && contexts.TryGetValue(contextRef, out Format? found) ? found : new Format(0, 1, 1000, 1000);
            if (format.X < 0 || format.Y < 0)
            {
                continue;
            }

            List<Vector2> points = [];
            foreach ((double x, double y) in Points(trace.Value, format.X, format.Y))
            {
                points.Add(new Vector2((float)(x / format.PerCmX), (float)(y / format.PerCmY)));
            }

            if (points.Count > 0)
            {
                traces.Add(new Trace(points, brushRef is not null && brushes.TryGetValue(brushRef, out Brush? brush) ? brush : fallback));
            }
        }

        return traces;
    }

    private static string? Ref(XElement element, string name) => ((string?)element.Attribute(name))?.TrimStart('#');

    /// <summary>A channel's resolution in units per centimetre, from its channel properties; 1,000 (hundredths of a millimetre) by default.</summary>
    private static float PerCm(XElement context, string channel)
    {
        foreach (XElement property in context.Descendants(InkMl + "channelProperty"))
        {
            if ((string?)property.Attribute("channel") == channel && (string?)property.Attribute("name") == "resolution"
                && float.TryParse((string?)property.Attribute("value"), NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && value > 0)
            {
                return (string?)property.Attribute("units") switch
                {
                    "1/mm" => value * 10,
                    "1/in" => value / 2.54f,
                    "1/m" => value / 100,
                    _ => value,
                };
            }
        }

        return 1000;
    }

    private static Brush BrushOf(XElement brush)
    {
        string? Property(string name) => brush.Elements(InkMl + "brushProperty").FirstOrDefault(p => (string?)p.Attribute("name") == name)?.Attribute("value")?.Value;
        float Length(string name, float fallback)
        {
            XElement? property = brush.Elements(InkMl + "brushProperty").FirstOrDefault(p => (string?)p.Attribute("name") == name);
            if (!float.TryParse((string?)property?.Attribute("value"), NumberStyles.Float, CultureInfo.InvariantCulture, out float value))
            {
                return fallback;
            }

            return (string?)property!.Attribute("units") switch
            {
                "mm" => value / 10,
                "in" => value * 2.54f,
                "himetric" => value / 1000,
                _ => value,
            };
        }

        Rgba8 color = new(0, 0, 0, 255);
        if (Property("color") is { Length: 7 } hex && hex[0] == '#' && uint.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb))
        {
            color = new Rgba8((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
        }

        if (int.TryParse(Property("transparency"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int transparency))
        {
            color = color with { A = (byte)(255 - Math.Clamp(transparency, 0, 255)) };
        }

        float width = Length("width", 0.053f);
        return new Brush(color, width, Length("height", width), Property("tip") == "rectangle", Property("rasterOp") == "maskPen");
    }

    /// <summary>
    /// A trace's points (InkML 1.0, 3.2.1): points apart by commas, values by spaces or signs; a value after <c>!</c> is
    /// explicit, after <c>'</c> a first difference and after <c>"</c> a second, each channel keeping its mode until changed.
    /// </summary>
    private static IEnumerable<(double X, double Y)> Points(string data, int x, int y)
    {
        // Only the two channels drawn are followed: each one's value, velocity and mode.
        Followers state = new(x, y);
        int channel = 0;
        bool any = false;
        int i = 0;
        while (i <= data.Length)
        {
            char c = i < data.Length ? data[i] : ',';
            if (c == ',')
            {
                if (any)
                {
                    yield return (state.X.Value, state.Y.Value);
                }

                channel = 0;
                any = false;
                i++;
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            if (c is '!' or '\'' or '"')
            {
                state.Mode(channel, c);
                i++;
                continue;
            }

            int start = i;
            if (c is '-' or '+')
            {
                i++;
            }

            bool dot = false;
            while (i < data.Length && (char.IsAsciiDigit(data[i]) || (data[i] == '.' && !dot)))
            {
                dot |= data[i] == '.';
                i++;
            }

            if (i == start || !double.TryParse(data.AsSpan(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
            {
                // T, F, * and ? (booleans and unchanged or unknown values) are skipped as unchanged.
                i = Math.Max(i, start + 1);
                channel++;
                continue;
            }

            any |= state.Add(channel, number);
            channel++;
        }
    }

    /// <summary>One followed channel: its value, its velocity and how its next number is read.</summary>
    private struct Followed
    {
        public double Value;
        private double velocity;
        private char mode;

        public void SetMode(char next) => mode = next;

        public void Add(double number)
        {
            velocity = mode switch
            {
                '\'' => number,
                '"' => velocity + number,
                _ => number - Value,
            };
            Value += velocity;
        }
    }

    /// <summary>The X and Y channels, at their places among a trace's values.</summary>
    private sealed class Followers(int atX, int atY)
    {
        public Followed X;
        public Followed Y;

        public void Mode(int channel, char mode)
        {
            if (channel == atX)
            {
                X.SetMode(mode);
            }

            if (channel == atY)
            {
                Y.SetMode(mode);
            }
        }

        /// <summary>Takes a number at <paramref name="channel"/>; returns whether it was one of the channels drawn.</summary>
        public bool Add(int channel, double number)
        {
            if (channel == atX)
            {
                X.Add(number);
            }
            else if (channel == atY)
            {
                Y.Add(number);
            }
            else
            {
                return false;
            }

            return true;
        }
    }
}
