using System.Globalization;
using System.Xml.Linq;

using Egami;
using Egami.Drawing;
using Egami.Pixels;
using Egami.Svg;

using Egap.Documents;
using Egap.Documents.Pdf;
using Egap.Pdf;
using Egap.Pdf.Images;
using Egap.Presentations.Pptx;

namespace Egap.Presentations;

internal static partial class PdfToPresentation
{
    /// <summary>The namespace of PowerPoint's SVG picture extension (<c>asvg:svgBlip</c>).</summary>
    private static readonly XNamespace Asvg = "http://schemas.microsoft.com/office/drawing/2016/SVG/main";

    /// <summary>The extension URI that holds a picture's SVG beside its PNG.</summary>
    private const string SvgExtension = "{96DAC541-7B7A-43D3-8B79-37D633B846F1}";

    /// <summary>How a clip meets what is painted through it.</summary>
    private enum ClipFit
    {
        /// <summary>The clips do not cut it.</summary>
        Inside,

        /// <summary>Rectangles cut it to a box.</summary>
        Cut,

        /// <summary>The clips hide all of it.</summary>
        Outside,

        /// <summary>A clip of another shape cuts it, which a shape cannot follow.</summary>
        Unknown,
    }

    /// <summary>
    /// The SVG with its hairlines' non-scaling strokes (which PowerPoint scales all the same) made strokes of that width
    /// in their own units: the width divided by the scale of the element's matrix.
    /// </summary>
    internal static byte[] FixedStrokes(byte[] svg)
    {
        XDocument document;
        using (MemoryStream input = new(svg))
        {
            document = XDocument.Load(input, LoadOptions.PreserveWhitespace);
        }

        bool changed = false;
        foreach (XElement element in document.Descendants())
        {
            if ((string?)element.Attribute("vector-effect") != "non-scaling-stroke"
                || !double.TryParse((string?)element.Attribute("stroke-width") ?? "1", NumberStyles.Float, CultureInfo.InvariantCulture, out double width))
            {
                continue;
            }

            double scale = 1;
            if ((string?)element.Attribute("transform") is string transform && transform.StartsWith("matrix(", StringComparison.Ordinal) && transform.EndsWith(')'))
            {
                string[] values = transform[7..^1].Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
                if (values.Length == 6 && double.TryParse(values[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double a)
                    && double.TryParse(values[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double b)
                    && double.TryParse(values[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double c)
                    && double.TryParse(values[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double d)
                    && Math.Sqrt(Math.Abs((a * d) - (b * c))) is double s && s > 1e-9 && double.IsFinite(s))
                {
                    scale = s;
                }
            }

            element.SetAttributeValue("vector-effect", null);
            element.SetAttributeValue("stroke-width", (width / scale).ToString("0.#####", CultureInfo.InvariantCulture));
            changed = true;
        }

        if (!changed)
        {
            return svg;
        }

        using MemoryStream output = new();
        using (System.Xml.XmlWriter writer = System.Xml.XmlWriter.Create(output, new System.Xml.XmlWriterSettings { Encoding = new System.Text.UTF8Encoding(false) }))
        {
            document.Save(writer);
        }

        return output.ToArray();
    }

    private sealed partial class SlideWriter
    {
        /// <summary>The most subpaths a filled path is compared part by part through; one of more is kept as a picture.</summary>
        private const int MaxComparedParts = 20_000;

        /// <summary>The most clipping paths a drawing is read through to make a shape of it; one under more is kept as a picture.</summary>
        private const int MaxClips = 1000;

        private readonly Dictionary<PdfObject, ImageColorSpace?> spaces = new(ReferenceEqualityComparer.Instance);
        private Dictionary<PagePath, SceneShape>? kinds;

        /// <summary>
        /// A figure: a lone image as that image; drawings of no more than <see cref="PdfToPresentationOptions.MaxFigureShapes"/>
        /// paths, shadings and images as editable shapes, grouped; more as one picture in SVG with a PNG beside it; and a
        /// drawing shapes cannot hold (blend modes, soft masks, clips of other shapes, tiling patterns) as a PNG of its box.
        /// <paramref name="picture"/> makes it the SVG picture whatever its size, to keep the slide within its shapes.
        /// </summary>
        private XElement? Figure(FigureDraft figure, List<PageShading> shadings, bool picture = false)
        {
            if (figure.Images.Count == 1 && figure.Paths.Count == 0 && shadings.Count == 0)
            {
                return Loose(figure.Images[0], figure.AltText);
            }

            int count = figure.Paths.Count + figure.Images.Count + shadings.Count;
            DrawingStatistics? statistics = options.Statistics;
            if (statistics is not null)
            {
                statistics.Figures++;
            }

            if (!picture && count <= options.MaxFigureShapes && Drawn(figure, shadings) is List<XElement> shapes)
            {
                if (statistics is not null)
                {
                    statistics.Kept += count;
                    statistics.Sizes.Add((count, true));
                }

                return shapes.Count switch
                {
                    0 => null,
                    1 when figure.AltText is not { Length: > 0 } => shapes[0],
                    _ => Group(shapes, "Figure", figure.AltText),
                };
            }

            if (statistics is not null)
            {
                statistics.Pictured += count;
                statistics.PicturedFigures++;
                statistics.Sizes.Add((count, false));
            }

            if (picture || count > options.MaxFigureShapes)
            {
                warnings.Add(ConversionWarningKind.LayoutApproximated, "Drawings of more shapes than the limit were kept as pictures.");
                return Vector(figure.Box, "Figure", figure.AltText);
            }

            warnings.Add(ConversionWarningKind.LayoutApproximated, "Drawings that shapes cannot hold were kept as pictures.");
            return Region(figure.Box, "Figure", figure.AltText);
        }

        /// <summary>A figure's paths, shadings and images as shapes in the order the page paints them; null when one cannot be a shape.</summary>
        private List<XElement>? Drawn(FigureDraft figure, List<PageShading> shadings)
        {
            List<(int Order, object Item)> items = new(figure.Paths.Count + figure.Images.Count + shadings.Count);
            items.AddRange(figure.Paths.Select(p => (p.Paint?.Sequence ?? int.MaxValue, (object)p)));
            items.AddRange(figure.Images.Select(i => (i.Paint?.Sequence ?? int.MaxValue, (object)i)));
            items.AddRange(shadings.Select(s => (s.Paint?.Sequence ?? int.MaxValue, (object)s)));
            List<XElement> shapes = new(items.Count);
            foreach ((int _, object item) in items.OrderBy(i => i.Order))
            {
                cancellationToken.ThrowIfCancellationRequested();
                (bool ok, XElement? shape) = item switch
                {
                    PagePath path => Path(path),
                    PageImage image => Drawn(image),
                    PageShading shading => Shaded(shading),
                    _ => (true, null),
                };
                if (!ok)
                {
                    return null;
                }

                if (shape is not null)
                {
                    shapes.Add(shape);
                }
            }

            return shapes;
        }

        /// <summary>
        /// A painted path as a shape with its fill (a colour, a gradient or a preset pattern, with its alpha) and outline (width,
        /// colour, dashes, caps and joins); not ok when a blend mode, soft mask, clip or fill shapes cannot hold changes it, and
        /// no shape for one that paints nothing visible.
        /// </summary>
        private (bool Ok, XElement? Shape) Path(PagePath path, bool roundedPreset = false)
        {
            PagePaint? paint = path.Paint;
            PageBox b = path.Bounds;
            if (paint is null || paint.Blended || paint.StrokePattern is not null)
            {
                return (false, null);
            }

            if (!Placeable(b) && !(b.Width == 0 ^ b.Height == 0))
            {
                return (true, null);
            }

            kinds ??= scene.Shapes.ToDictionary(s => s.Path, ReferenceEqualityComparer.Instance as IEqualityComparer<PagePath>);
            SceneShape? known = kinds.GetValueOrDefault(path);
            SceneShapeKind kind = known?.Kind ?? SceneShapeKind.Other;
            (ClipFit fit, PageBox cut) = Fit(paint.Clips, b);
            switch (fit)
            {
                case ClipFit.Outside:
                    return (true, null);
                case ClipFit.Unknown:
                    return (false, null);
                case ClipFit.Cut when kind == SceneShapeKind.Rectangle && !path.Stroked:
                    b = cut;
                    break;
                case ClipFit.Cut:
                    return (false, null);
            }

            XElement? fill = null;
            if (path.Filled)
            {
                if (paint.FillPattern is PdfObject pattern)
                {
                    fill = PatternFill(pattern, paint.PatternMatrix, b, paint.FillAlpha);
                }
                else if (Rgb(path.FillColor) is Rgba8 colour)
                {
                    fill = Solid(colour, paint.FillAlpha);
                }

                if (fill is null || (!paint.EvenOdd && Overlapping(path.Segments, cancellationToken)))
                {
                    return (false, null);
                }
            }

            XElement? line = null;
            if (path.Stroked)
            {
                if (Rgb(path.StrokeColor) is not Rgba8 colour)
                {
                    return (false, null);
                }

                line = Outline(path.LineWidth, colour, paint);
            }

            if (fill is null && line is null)
            {
                return (true, null);
            }

            double x0 = left + (b.Left * emus), y0 = top + (b.Top * emus), w = b.Width * emus, h = b.Height * emus;
            bool flipV = false;
            XElement geometry;
            switch (kind)
            {
                case SceneShapeKind.Rectangle:
                    geometry = Preset("rect");
                    break;
                case SceneShapeKind.RoundedRectangle when roundedPreset && known is not null:
                    geometry = RoundedRectangle(known);
                    break;
                case SceneShapeKind.Ellipse:
                    geometry = Preset("ellipse");
                    break;
                case SceneShapeKind.Line when known is not null:
                    geometry = Preset("line");
                    flipV = (known.End.X - known.Start.X) * (known.End.Y - known.Start.Y) < 0;
                    if (line is null)
                    {
                        // A filled rectangle with no width or height: a line in its colour, as thin as can be seen.
                        line = Outline(0, Rgb(path.FillColor) ?? new Rgba8(0, 0, 0, 255), paint);
                        fill = null;
                    }

                    break;
                default:
                    geometry = Freeform(path.Segments, b, w, h, path.Filled);
                    break;
            }

            return (true, Sp("Freeform", Transform(x0 + (w / 2), y0 + (h / 2), w, h, 0, false, flipV), geometry, fill ?? new XElement(A + "noFill"),
                line ?? new XElement(A + "ln", new XElement(A + "noFill"))));
        }

        /// <summary>
        /// A shading painted with <c>sh</c> as a shape the shape of its clip with a gradient fill; not ok when the shading or
        /// the clips are ones a shape cannot hold.
        /// </summary>
        private (bool Ok, XElement? Shape) Shaded(PageShading shading)
        {
            if (shading.Paint is not PagePaint paint || paint.Blended || shading.Shading is null)
            {
                return (false, null);
            }

            if (paint.Clips.Count > MaxClips)
            {
                return (false, null);
            }

            PageBox box = shading.Bounds;
            if (box.IsEmpty || !Placeable(box))
            {
                return (true, null);
            }

            // A clip that is no rectangle gives the shape, when every other clip is a rectangle that holds it whole. Else the
            // shading's box is the shape, when no clip cuts it.
            PageClip? shaped = paint.Clips.FirstOrDefault(c => !c.Bounds.IsEmpty && !IsBox(c.Segments, out _));
            IReadOnlyList<PdfPathSegment>? outline = null;
            if (shaped is not null)
            {
                if (paint.Clips.All(c => ReferenceEquals(c, shaped) || (IsBox(c.Segments, out PageBox r) && Holds(r, shaped.Bounds))))
                {
                    outline = shaped.Segments;
                    box = shaped.Bounds;
                }
                else if (Fit(paint.Clips, box).Fit != ClipFit.Inside)
                {
                    return (false, null);
                }
            }

            if (Gradient(shading.Shading, shading.Matrix, box, paint.FillAlpha) is not XElement fill)
            {
                return (false, null);
            }

            double x0 = left + (box.Left * emus), y0 = top + (box.Top * emus), w = box.Width * emus, h = box.Height * emus;
            XElement geometry = outline is null ? Preset("rect") : Freeform(outline, box, w, h, filled: true);
            return (true, Sp("Shading", Transform(x0 + (w / 2), y0 + (h / 2), w, h, 0, false, false), geometry, fill, new XElement(A + "ln", new XElement(A + "noFill"))));
        }

        /// <summary>An image in a figure as a picture, cut by rectangular clips; not ok when a clip of another shape or a blend changes it.</summary>
        private (bool Ok, XElement? Shape) Drawn(PageImage image, string? description = null)
        {
            PagePaint? paint = image.Paint;
            if (paint is null || paint.Blended || pictures.Of(Match(image)) is null)
            {
                return (false, null);
            }

            // Only what clips cut of the part on the page matters.
            (ClipFit fit, PageBox cut) = Fit(paint.Clips, Seen(image.Bounds));
            if (fit == ClipFit.Outside)
            {
                return (true, null);
            }

            if (fit == ClipFit.Unknown || (fit == ClipFit.Cut && !Upright(image)))
            {
                return (false, null);
            }

            XElement? picture = Image(image, description, fit == ClipFit.Cut ? cut : null);
            if (picture is not null && paint.FillAlpha < 0.999)
            {
                picture.Descendants(A + "blip").FirstOrDefault()?.Add(new XElement(A + "alphaModFix", new XAttribute("amt", PptxNames.Text(Share(paint.FillAlpha)))));
            }

            return (true, picture);
        }

        /// <summary>An outline: its width (at least half a point, as PowerPoint shows thinner lines no thinner), colour, dashes, cap and join.</summary>
        private XElement Outline(double width, Rgba8 colour, PagePaint paint)
        {
            double w = Math.Max(width, 0.5);
            XElement line = new(A + "ln", new XAttribute("w", PptxNames.Text(Math.Max(Length(w), 1))),
                new XAttribute("cap", paint.LineCap switch { 1 => "rnd", 2 => "sq", _ => "flat" }), Solid(colour, paint.StrokeAlpha));
            IReadOnlyList<double> dash = paint.Dash;
            if (dash.Count > 0 && dash.All(d => d >= 0 && double.IsFinite(d)) && dash.Any(d => d > 0))
            {
                // Lengths are thousandths of a percent of the line's width; an odd list repeats, as in PDF. PDF adds round and
                // square caps to each dash's ends, PowerPoint draws them within it: its dashes are a width longer, its gaps a
                // width shorter.
                List<double> lengths = [.. dash, .. dash.Count % 2 == 1 ? dash : []];
                double caps = paint.LineCap is 1 or 2 ? width : 0;
                XElement dashes = new(A + "custDash");
                bool gaps = false;
                for (int i = 0; i + 1 < lengths.Count && i < 20; i += 2)
                {
                    double gap = lengths[i + 1] - caps;
                    gaps |= gap > 0.01;
                    dashes.Add(new XElement(A + "ds", new XAttribute("d", PptxNames.Text(Relative(lengths[i] + caps))), new XAttribute("sp", PptxNames.Text(Relative(Math.Max(gap, 0))))));
                }

                if (gaps)
                {
                    line.Add(dashes);
                }
            }

            line.Add(paint.LineJoin switch
            {
                1 => new XElement(A + "round"),
                2 => new XElement(A + "bevel"),
                _ => new XElement(A + "miter", new XAttribute("lim", PptxNames.Text((long)Math.Round(Math.Clamp(paint.MiterLimit, 1, 1000) * 100000)))),
            });
            return line;

            long Relative(double length) => Math.Clamp((long)Math.Round(length / w * 100000), 0, 100_000_000);
        }

        /// <summary>A fill with a pattern: a shading pattern as a gradient, a tiling pattern as a preset that looks the same; null for others.</summary>
        private XElement? PatternFill(PdfObject pattern, PdfMatrix matrix, PageBox box, double alpha)
        {
            PdfDictionary? dictionary = pattern switch
            {
                PdfStream stream => stream.Dictionary,
                PdfDictionary d => d,
                _ => null,
            };
            return dictionary?.GetNumber("PatternType") switch
            {
                2 when dictionary.Get("Shading")?.Resolve() is PdfObject shading => Gradient(shading, matrix, box, alpha),
                1 when pattern is PdfStream tile => Preset(tile, matrix, alpha),
                _ => null,
            };
        }

        /// <summary>
        /// An axial or radial shading as a gradient over <paramref name="box"/> (page points): its function sampled into stops
        /// placed where the shading puts them in the box. Null for other shadings, a radial one whose circles do not share a
        /// centre, and one that leaves part of the box unpainted.
        /// </summary>
        private static XElement? Gradient(PdfObject shading, PdfMatrix matrix, PageBox box, double alpha)
        {
            PdfDictionary? d = shading switch
            {
                PdfStream stream => stream.Dictionary,
                PdfDictionary dictionary => dictionary,
                _ => null,
            };
            if (d is null || d.GetNumber("ShadingType") is not (2 or 3) || d.Get<PdfArray>("Coords") is not PdfArray coords || box.Width <= 0 || box.Height <= 0)
            {
                return null;
            }

            int type = (int)d.GetNumber("ShadingType")!.Value;
            PdfFunction function;
            ImageColorSpace space;
            try
            {
                function = PdfFunction.Read(d.Get("Function")?.Resolve() ?? PdfNull.Instance);
                space = ImageColorSpace.Read(d.Get("ColorSpace")?.Resolve(), null, null);
            }
            catch (Exception e) when (e is PdfException or ArgumentException or InvalidDataException or NotSupportedException or InvalidCastException
                or IndexOutOfRangeException or InvalidOperationException)
            {
                return null;
            }

            if (function.Outputs != space.Components || function.Inputs != 1)
            {
                return null;
            }

            PdfArray? domain = d.Get<PdfArray>("Domain") is { Count: >= 2 } inputs ? inputs : null;
            PdfArray? extend = d.Get<PdfArray>("Extend") is { Count: >= 2 } ends ? ends : null;
            double t0 = domain?.GetNumber(0) ?? 0, t1 = domain?.GetNumber(1) ?? 1;
            bool extendStart = extend?.Get(0) is PdfBoolean { Value: true }, extendEnd = extend?.Get(1) is PdfBoolean { Value: true };
            double[] values = new double[Math.Max(function.Outputs, 1)];
            double[] rgb = new double[3];

            Rgba8 At(double s)
            {
                double t = t0 + (Math.Clamp(s, 0, 1) * (t1 - t0));
                function.Evaluate([t], values);
                space.ToRgb(values, rgb);
                return new Rgba8(Byte(rgb[0]), Byte(rgb[1]), Byte(rgb[2]), 255);
            }

            PdfPoint[] corners = [new(box.Left, box.Top), new(box.Right, box.Top), new(box.Right, box.Bottom), new(box.Left, box.Bottom)];
            if (type == 2)
            {
                if (coords.Count < 4 || coords.GetNumber(0) is not double x0 || coords.GetNumber(1) is not double y0 || coords.GetNumber(2) is not double x1
                    || coords.GetNumber(3) is not double y1)
                {
                    return null;
                }

                PdfPoint p0 = matrix.Transform(new PdfPoint(x0, y0)), p1 = matrix.Transform(new PdfPoint(x1, y1));
                double vx = p1.X - p0.X, vy = p1.Y - p0.Y, length2 = (vx * vx) + (vy * vy);
                if (!(length2 > 1e-9) || !double.IsFinite(length2))
                {
                    return null;
                }

                // Where the box's corners fall along the axis, 0 at its start and 1 at its end.
                double[] along = [.. corners.Select(c => (((c.X - p0.X) * vx) + ((c.Y - p0.Y) * vy)) / length2)];
                double from = along.Min(), to = along.Max();
                if ((!extendStart && from < -0.01) || (!extendEnd && to > 1.01) || !(to - from > 1e-9))
                {
                    return null;
                }

                List<(double Position, Rgba8 Colour)> stops = Stops(from, to, [0, 1], s => At(s), s => (s - from) / (to - from));
                return new XElement(A + "gradFill", new XAttribute("rotWithShape", "1"), StopList(stops, alpha),
                    new XElement(A + "lin", new XAttribute("ang", PptxNames.Text((long)Math.Round(Degrees(vx, vy) * 60000) % 21_600_000)), new XAttribute("scaled", "0")));
            }

            if (coords.Count < 6 || coords.GetNumber(0) is not double cx0 || coords.GetNumber(1) is not double cy0 || coords.GetNumber(2) is not double r0
                || coords.GetNumber(3) is not double cx1 || coords.GetNumber(4) is not double cy1 || coords.GetNumber(5) is not double r1)
            {
                return null;
            }

            // Circles stay circles only under a matrix that scales both ways alike and does not shear.
            double a = matrix.A, b = matrix.B, c = matrix.C, dd = matrix.D;
            double sx = Math.Sqrt((a * a) + (b * b)), sy = Math.Sqrt((c * c) + (dd * dd));
            if (Math.Abs(sx - sy) > 0.01 * Math.Max(sx, sy) || Math.Abs((a * c) + (b * dd)) > 0.01 * sx * sy || Math.Abs(cx0 - cx1) + Math.Abs(cy0 - cy1) > 1e-6 * (Math.Abs(r1) + 1)
                || r0 < 0 || r1 <= r0)
            {
                return null;
            }

            PdfPoint centre = matrix.Transform(new PdfPoint(cx0, cy0));
            double inner = r0 * sx, outer = r1 * sx;

            // PowerPoint places a circle gradient's centre off the box's middle otherwise than PDF: only a centred one is kept.
            if (Math.Abs(centre.X - box.CenterX) > 0.01 * box.Width + 0.05 || Math.Abs(centre.Y - box.CenterY) > 0.01 * box.Height + 0.05)
            {
                return null;
            }

            // PowerPoint's circle gradient runs from its centre to the box's farthest corner.
            double reach = corners.Max(p => Math.Sqrt(((p.X - centre.X) * (p.X - centre.X)) + ((p.Y - centre.Y) * (p.Y - centre.Y))));
            // The centre is in the box: without Extend at the start, the disc inside the inner circle stays unpainted.
            if (!(reach > 1e-9) || (!extendEnd && reach > outer * 1.01) || (!extendStart && inner > 0.01))
            {
                return null;
            }

            // Stops along the radius from the centre (0) to the farthest corner (1), each the shading's colour at that distance.
            List<(double Position, Rgba8 Colour)> rings = Stops(0, reach, [inner, outer], r => At((r - inner) / (outer - inner)), r => r / reach);
            return new XElement(A + "gradFill", new XAttribute("rotWithShape", "1"), StopList(rings, alpha),
                new XElement(A + "path", new XAttribute("path", "circle"), new XElement(A + "fillToRect",
                    new XAttribute("l", PptxNames.Text(Share((centre.X - box.Left) / box.Width))), new XAttribute("t", PptxNames.Text(Share((centre.Y - box.Top) / box.Height))),
                    new XAttribute("r", PptxNames.Text(Share((box.Right - centre.X) / box.Width))), new XAttribute("b", PptxNames.Text(Share((box.Bottom - centre.Y) / box.Height))))));
        }

        /// <summary>
        /// Gradient stops for a span of a shading from <paramref name="from"/> to <paramref name="to"/>: colours sampled along it
        /// (and at the <paramref name="knees"/>, where the colour stops changing) and dropped where their neighbours already
        /// give them to within a step of 8-bit colour.
        /// </summary>
        private static List<(double Position, Rgba8 Colour)> Stops(double from, double to, double[] knees, Func<double, Rgba8> colour, Func<double, double> position)
        {
            const int Samples = 64;
            SortedSet<double> at = [];
            for (int i = 0; i <= Samples; i++)
            {
                at.Add(from + ((to - from) * i / Samples));
            }

            foreach (double knee in knees)
            {
                if (knee > from && knee < to)
                {
                    at.Add(knee);
                }
            }

            List<(double Position, Rgba8 Colour)> all = [.. at.Select(s => (Math.Clamp(position(s), 0, 1), colour(s)))];
            List<(double Position, Rgba8 Colour)> kept = [all[0]];
            int start = 0;
            for (int end = 2; end < all.Count; end++)
            {
                // Keep the point before end when the line from the last kept stop to end misses any point between.
                for (int i = start + 1; i < end; i++)
                {
                    if (!Between(all[start], all[end], all[i]))
                    {
                        kept.Add(all[end - 1]);
                        start = end - 1;
                        break;
                    }
                }
            }

            kept.Add(all[^1]);
            return kept;

            static bool Between((double Position, Rgba8 Colour) a, (double Position, Rgba8 Colour) b, (double Position, Rgba8 Colour) p)
            {
                double span = b.Position - a.Position;
                double f = span > 1e-12 ? (p.Position - a.Position) / span : 0;
                return Near(a.Colour.R, b.Colour.R, p.Colour.R, f) && Near(a.Colour.G, b.Colour.G, p.Colour.G, f) && Near(a.Colour.B, b.Colour.B, p.Colour.B, f);
            }

            static bool Near(byte a, byte b, byte p, double f)
            {
                double light = Math.Pow(Math.Pow(a / 255.0, 2.2) + ((Math.Pow(b / 255.0, 2.2) - Math.Pow(a / 255.0, 2.2)) * f), 1 / 2.2) * 255;
                return Math.Abs(a + ((b - a) * f) - p) <= 1.5 && Math.Abs(light - p) <= 1.5;
            }
        }

        private static XElement StopList(List<(double Position, Rgba8 Colour)> stops, double alpha)
        {
            return new XElement(A + "gsLst", stops.Select(s => new XElement(A + "gs", new XAttribute("pos", PptxNames.Text(Share(s.Position))), Solid(s.Colour, alpha).Elements())));
        }

        /// <summary>
        /// The colour of a PDF colour in sRGB, through its colour space as Egap's renderer reads it (separations, DeviceN,
        /// ICC and Lab among them); null for a pattern or a space that cannot be read.
        /// </summary>
        private Rgba8? Rgb(PdfColor colour)
        {
            if (colour.Pattern is not null)
            {
                return null;
            }

            if (!spaces.TryGetValue(colour.Space, out ImageColorSpace? space))
            {
                try
                {
                    space = ImageColorSpace.Read(colour.Space, null, null);
                }
                catch (Exception e) when (e is PdfException or ArgumentException or InvalidDataException or NotSupportedException or InvalidCastException
                    or IndexOutOfRangeException or InvalidOperationException)
                {
                    space = null;
                }

                spaces[colour.Space] = space;
            }

            if (space is null || space.Components != colour.Components.Count)
            {
                return ModelColors.Exact(colour);
            }

            Span<double> rgb = stackalloc double[3];
            space.ToRgb(colour.Components.ToArray(), rgb);
            return new Rgba8(Byte(rgb[0]), Byte(rgb[1]), Byte(rgb[2]), 255);
        }

        /// <summary>
        /// How <paramref name="clips"/> meet <paramref name="bounds"/>: rectangles that hold it are passed over and those that
        /// cut it make a box; a clip of another shape is passed over only when it holds the bounds' corners and edges' middles.
        /// </summary>
        private static (ClipFit Fit, PageBox Box) Fit(IReadOnlyList<PageClip> clips, PageBox bounds)
        {
            if (clips.Count > MaxClips)
            {
                return (ClipFit.Unknown, default);
            }

            if (clips.Count == 0)
            {
                return (ClipFit.Inside, bounds);
            }

            PageBox box = bounds;
            bool cut = false;
            foreach (PageClip clip in clips)
            {
                if (IsBox(clip.Segments, out PageBox rectangle))
                {
                    if (Holds(rectangle, box))
                    {
                        continue;
                    }

                    box = box.Intersect(rectangle);
                    if (box.IsEmpty || box.Width < 0.01 && box.Height < 0.01)
                    {
                        return (ClipFit.Outside, default);
                    }

                    cut = true;
                    continue;
                }

                if (clip.Bounds.Intersect(box).IsEmpty)
                {
                    return (ClipFit.Outside, default);
                }

                if (!Holds(clip.Bounds, box) || !Covers(clip, box))
                {
                    return (ClipFit.Unknown, default);
                }
            }

            return cut ? (ClipFit.Cut, box) : (ClipFit.Inside, bounds);
        }

        /// <summary>Whether <paramref name="outer"/> holds <paramref name="inner"/>, give or take <paramref name="slack"/> points.</summary>
        private static bool Holds(PageBox outer, PageBox inner, double slack = 0.25)
        {
            return inner.Left >= outer.Left - slack && inner.Top >= outer.Top - slack && inner.Right <= outer.Right + slack && inner.Bottom <= outer.Bottom + slack;
        }

        /// <summary>Whether two boxes share more than their edges; a line, which has no width or no height, when it runs inside the other.</summary>
        private static bool Meets(PageBox a, PageBox b) =>
            a.Left < b.Right - 0.5 && a.Right > b.Left + 0.5 && a.Top < b.Bottom - 0.5 && a.Bottom > b.Top + 0.5;

        /// <summary>Whether a clip holds a box's corners and the middles of its edges and its centre.</summary>
        private static bool Covers(PageClip clip, PageBox box)
        {
            List<List<PdfPoint>> rings = Flatten(clip.Segments);
            double inset = 0.01;
            PdfPoint[] probes =
            [
                new(box.Left + inset, box.Top + inset), new(box.Right - inset, box.Top + inset), new(box.Right - inset, box.Bottom - inset), new(box.Left + inset, box.Bottom - inset),
                new(box.CenterX, box.Top + inset), new(box.Right - inset, box.CenterY), new(box.CenterX, box.Bottom - inset), new(box.Left + inset, box.CenterY),
                new(box.CenterX, box.CenterY),
            ];
            return probes.All(p => Winding(rings, p, clip.EvenOdd));
        }

        /// <summary>Whether a point is inside rings under the even-odd or nonzero rule.</summary>
        private static bool Winding(List<List<PdfPoint>> rings, PdfPoint p, bool evenOdd)
        {
            int winding = 0, crossings = 0;
            foreach (List<PdfPoint> ring in rings)
            {
                for (int i = 0; i < ring.Count; i++)
                {
                    PdfPoint a = ring[i], b = ring[(i + 1) % ring.Count];
                    if ((a.Y <= p.Y) != (b.Y <= p.Y))
                    {
                        double x = a.X + ((p.Y - a.Y) / (b.Y - a.Y) * (b.X - a.X));
                        if (x > p.X)
                        {
                            crossings++;
                            winding += b.Y > a.Y ? 1 : -1;
                        }
                    }
                }
            }

            return evenOdd ? crossings % 2 == 1 : winding != 0;
        }

        /// <summary>A path's subpaths as closed polygons, curves cut into eight lines each.</summary>
        private static List<List<PdfPoint>> Flatten(IReadOnlyList<PdfPathSegment> segments)
        {
            List<List<PdfPoint>> rings = [];
            List<PdfPoint>? ring = null;
            PdfPoint current = default;
            foreach (PdfPathSegment segment in segments)
            {
                switch (segment.Verb)
                {
                    case PdfPathVerb.MoveTo:
                        ring = [segment.Point];
                        rings.Add(ring);
                        current = segment.Point;
                        break;
                    case PdfPathVerb.LineTo:
                        if (ring is null)
                        {
                            ring = [current];
                            rings.Add(ring);
                        }

                        ring.Add(segment.Point);
                        current = segment.Point;
                        break;
                    case PdfPathVerb.CurveTo:
                        if (ring is null)
                        {
                            ring = [current];
                            rings.Add(ring);
                        }

                        for (int i = 1; i <= 8; i++)
                        {
                            double t = i / 8.0, u = 1 - t;
                            ring.Add(new PdfPoint(
                                (u * u * u * current.X) + (3 * u * u * t * segment.Control1.X) + (3 * u * t * t * segment.Control2.X) + (t * t * t * segment.Point.X),
                                (u * u * u * current.Y) + (3 * u * u * t * segment.Control1.Y) + (3 * u * t * t * segment.Control2.Y) + (t * t * t * segment.Point.Y)));
                        }

                        current = segment.Point;
                        break;
                    case PdfPathVerb.Close:
                        if (ring is { Count: > 0 })
                        {
                            current = ring[0];
                        }

                        ring = null;
                        break;
                }
            }

            rings.RemoveAll(r => r.Count < 3);
            return rings;
        }

        /// <summary>
        /// Whether a path filled by the nonzero rule has a subpath inside another turning the same way: PowerPoint fills a
        /// shape's subpaths by the even-odd rule, which would leave a hole there. True too for a path of more subpaths than
        /// <see cref="MaxComparedParts"/>.
        /// </summary>
        private static bool Overlapping(IReadOnlyList<PdfPathSegment> segments, CancellationToken cancellationToken)
        {
            int moves = 0;
            foreach (PdfPathSegment segment in segments)
            {
                if (segment.Verb == PdfPathVerb.MoveTo && ++moves > MaxComparedParts)
                {
                    return true;
                }
            }

            if (moves < 2)
            {
                return false;
            }

            List<List<PdfPoint>> rings = Flatten(segments);
            List<(PageBox Box, double Area)> parts = [.. rings.Select(r => (PageBox.Around(r.ToArray()), Area(r)))];
            if (parts.Count > MaxComparedParts)
            {
                return true;
            }

            // Only a part that starts within another's width can be held by it: go through them from left to right.
            double[] lefts = [.. parts.Select(p => p.Box.Left)];
            int[] order = [.. Enumerable.Range(0, parts.Count)];
            Array.Sort(lefts, order);
            for (int i = 0; i < parts.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                (PageBox box, double area) = parts[i];
                int start = Array.BinarySearch(lefts, box.Left - 0.25);
                start = start < 0 ? ~start : start;
                while (start > 0 && lefts[start - 1] >= box.Left - 0.25)
                {
                    start--;
                }

                for (int k = start; k < lefts.Length && lefts[k] <= box.Right + 0.25; k++)
                {
                    int j = order[k];
                    if (i != j && Math.Sign(area) == Math.Sign(parts[j].Area) && Math.Abs(parts[j].Area) > 1e-6 && box.Intersect(parts[j].Box).Area > 1e-6
                        && Holds(box, parts[j].Box))
                    {
                        return true;
                    }
                }
            }

            return false;

            static double Area(List<PdfPoint> ring)
            {
                double sum = 0;
                for (int i = 0; i < ring.Count; i++)
                {
                    PdfPoint a = ring[i], b = ring[(i + 1) % ring.Count];
                    sum += (a.X * b.Y) - (b.X * a.Y);
                }

                return sum / 2;
            }
        }

        /// <summary>Whether a path is one axis-aligned rectangle, and which.</summary>
        private static bool IsBox(IReadOnlyList<PdfPathSegment> segments, out PageBox box)
        {
            box = PageBox.Empty;
            List<PdfPoint> points = [];
            foreach (PdfPathSegment segment in segments)
            {
                switch (segment.Verb)
                {
                    case PdfPathVerb.MoveTo when points.Count == 0:
                    case PdfPathVerb.LineTo when points.Count > 0:
                        points.Add(segment.Point);
                        break;
                    case PdfPathVerb.Close:
                        break;
                    default:
                        return false;
                }
            }

            if (points.Count == 5 && Math.Abs(points[4].X - points[0].X) < 1e-6 && Math.Abs(points[4].Y - points[0].Y) < 1e-6)
            {
                points.RemoveAt(4);
            }

            if (points.Count != 4)
            {
                return false;
            }

            for (int i = 0; i < 4; i++)
            {
                PdfPoint a = points[i], b = points[(i + 1) % 4];
                if (Math.Abs(a.X - b.X) > 1e-3 && Math.Abs(a.Y - b.Y) > 1e-3)
                {
                    return false;
                }
            }

            box = PageBox.Around([.. points]);
            return true;
        }

        /// <summary>Shapes as one group whose child space is the slide's, so they keep their places.</summary>
        private XElement Group(List<XElement> shapes, string name, string? description)
        {
            long x0 = long.MaxValue, y0 = long.MaxValue, x1 = long.MinValue, y1 = long.MinValue;
            foreach (XElement shape in shapes)
            {
                XElement? xfrm = shape.Element(P + "spPr")?.Element(A + "xfrm") ?? shape.Element(P + "grpSpPr")?.Element(A + "xfrm");
                if (xfrm?.Element(A + "off") is XElement off && xfrm.Element(A + "ext") is XElement ext)
                {
                    long x = (long)off.Attribute("x")!, y = (long)off.Attribute("y")!;
                    x0 = Math.Min(x0, x);
                    y0 = Math.Min(y0, y);
                    x1 = Math.Max(x1, x + (long)ext.Attribute("cx")!);
                    y1 = Math.Max(y1, y + (long)ext.Attribute("cy")!);
                }
            }

            if (x0 > x1)
            {
                (x0, y0, x1, y1) = (0, 0, 0, 0);
            }

            uint id = NewId();
            XElement properties = new(P + "cNvPr", new XAttribute("id", PptxNames.Text(id)), new XAttribute("name", name + " " + PptxNames.Text(id - 1)));
            if (description is { Length: > 0 })
            {
                properties.Add(new XAttribute("descr", Clean(description)));
            }

            static XElement Point(string element, string xName, long x, string yName, long y) => new(A + element, new XAttribute(xName, PptxNames.Text(x)), new XAttribute(yName, PptxNames.Text(y)));
            return new XElement(P + "grpSp",
                new XElement(P + "nvGrpSpPr", properties, new XElement(P + "cNvGrpSpPr"), new XElement(P + "nvPr")),
                new XElement(P + "grpSpPr", new XElement(A + "xfrm",
                    Point("off", "x", x0, "y", y0), Point("ext", "cx", x1 - x0, "cy", y1 - y0), Point("chOff", "x", x0, "y", y0), Point("chExt", "cx", x1 - x0, "cy", y1 - y0))),
                shapes);
        }

        /// <summary>A shape (<c>p:sp</c>) of the given transform, geometry, fill and outline.</summary>
        private XElement Sp(string name, XElement xfrm, XElement geometry, XElement fill, XElement line)
        {
            uint id = NewId();
            return new XElement(P + "sp",
                new XElement(P + "nvSpPr", new XElement(P + "cNvPr", new XAttribute("id", PptxNames.Text(id)), new XAttribute("name", name + " " + PptxNames.Text(id - 1))),
                    new XElement(P + "cNvSpPr"), new XElement(P + "nvPr")),
                new XElement(P + "spPr", xfrm, geometry, fill, line));
        }

        /// <summary>
        /// The page drawn over <paramref name="box"/> as a picture that holds it in SVG, scaling cleanly, with the PNG of
        /// <see cref="Region"/> for viewers that do not read SVG; the PNG alone when the SVG cannot be made.
        /// </summary>
        private XElement? Vector(PageBox box, string name, string? description)
        {
            if (Region(box, name, description) is not XElement picture)
            {
                return null;
            }

            box = box.Intersect(Content.Bounds);
            byte[] svg;
            try
            {
                using MemoryStream stream = new();
                // At four units a point: a hairline (a width of 0, drawn a unit wide) is then a quarter point, not a whole one.
                const float scale = 4;
                using (SvgCanvas canvas = new(stream, (float)box.Width * scale, (float)box.Height * scale))
                {
                    pdf.Pages[Content.Index].RenderTo(canvas, new PdfRenderOptions
                    {
                        Dpi = 72 * scale,
                        Region = new RectF((float)box.Left * scale, (float)box.Top * scale, (float)box.Width * scale, (float)box.Height * scale),
                        Annotations = PdfAnnotationRendering.None,
                        DrawText = false,
                    }, cancellationToken);
                }

                svg = FixedStrokes(stream.ToArray());
            }
            catch (Exception e) when (e is PdfException or ArgumentException or InvalidDataException or NotSupportedException or EgamiException or InvalidOperationException)
            {
                return picture;
            }

            string part = package.AddPart(package.UniqueName("/ppt/media/image", ".svg"), "image/svg+xml", svg).Name;
            string rid = NewRelationship();
            package.AddRelationship(slide.PartName, PptxNames.ImageRelationship, part, rid, external: false);
            picture.Descendants(A + "blip").First().Add(new XElement(A + "extLst", new XElement(A + "ext", new XAttribute("uri", SvgExtension),
                new XElement(Asvg + "svgBlip", new XAttribute(XNamespace.Xmlns + "asvg", Asvg.NamespaceName), new XAttribute(R + "embed", rid)))));
            return picture;
        }

        /// <summary>A solid fill of a colour and alpha.</summary>
        private static XElement Solid(Rgba8 colour, double alpha)
        {
            XElement fill = SolidFill(colour);
            if (alpha < 0.999 && fill.Elements().FirstOrDefault() is XElement value)
            {
                value.Add(new XElement(A + "alpha", new XAttribute("val", PptxNames.Text(Share(alpha)))));
            }

            return fill;
        }

        /// <summary>A share from 0 to 1 in DrawingML's thousandths of a percent.</summary>
        private static long Share(double share) => (long)Math.Round(Math.Clamp(double.IsFinite(share) ? share : 0, 0, 1) * 100000);

        private static byte Byte(double value) => (byte)Math.Round(Math.Clamp(double.IsFinite(value) ? value : 0, 0, 1) * 255);
    }
}
