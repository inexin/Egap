using System.Xml.Linq;

using Egami;
using Egami.Drawing;
using Egami.Pixels;

using Egap.Documents;
using Egap.Documents.Pdf;
using Egap.Pdf;
using Egap.Presentations.Pptx;

namespace Egap.Presentations;

internal static partial class PdfToPresentation
{
    /// <summary>The most pixels a drawn picture (a figure, a shading, an image that will not decode) is made of.</summary>
    private const double MaxPicturePixels = 25_000_000;

    /// <summary>The most shapes a slide holds, counting those in groups: more and PowerPoint grows slow to open and edit it.</summary>
    internal const int MaxSlideShapes = 2000;

    /// <summary>
    /// Writes one page onto its slide: the background, then pictures and shapes in the order the page paints them, then the
    /// text boxes over them all. Shapes go straight into the slide's shape tree with ids and relationship ids of its own.
    /// </summary>
    private sealed partial class SlideWriter
    {
        private static readonly XNamespace A = PptxNames.A;
        private static readonly XNamespace P = PptxNames.P;
        private static readonly XNamespace R = PptxNames.R;

        private readonly PdfDocument pdf;
        private readonly Presentation deck;
        private readonly Slide slide;
        private readonly PageScene scene;
        private readonly IReadOnlyDictionary<int, Slide> slides;
        private readonly PdfToPresentationOptions options;
        private readonly WarningCollector warnings;
        private readonly TextMeasurer measurer;
        private readonly CancellationToken cancellationToken;

        /// <summary>EMUs per page point on this slide.</summary>
        private readonly double emus;

        /// <summary>Where the page's top left sits on the slide, in EMUs.</summary>
        private readonly double left, top;

        private readonly PptxPackage package;
        private readonly XElement tree;
        private readonly HashSet<string> usedRelationships;
        private readonly Dictionary<string, string> media = [];
        private readonly Dictionary<SceneLink, XElement?> hyperlinks = [];
        private IReadOnlyList<PdfPlacedImage>? placed;
        private bool placedRead;
        private uint nextId;
        private int nextRelationship = 1;

        public SlideWriter(PdfDocument pdf, Presentation deck, Slide slide, PageScene scene, IReadOnlyDictionary<int, Slide> slides, PdfToPresentationOptions options,
            WarningCollector warnings, TextMeasurer measurer, double scale, double left, double top, CancellationToken cancellationToken)
        {
            this.pdf = pdf;
            this.deck = deck;
            this.slide = slide;
            this.scene = scene;
            this.slides = slides;
            this.options = options;
            this.warnings = warnings;
            this.measurer = measurer;
            this.cancellationToken = cancellationToken;
            emus = scale * EmusPerPoint;
            this.left = left;
            this.top = top;
            package = deck.Package;
            tree = slide.ShapeTree;
            usedRelationships = [.. package.Relationships(slide.PartName).Select(r => r.Id)];
            nextId = 1;
            foreach (XElement properties in tree.Descendants(P + "cNvPr"))
            {
                if (uint.TryParse((string?)properties.Attribute("id"), out uint id) && id > nextId)
                {
                    nextId = id;
                }
            }

            nextId++;
        }

        private PageContent Content => scene.Content;

        public void Write()
        {
            HashSet<object> done = new(ReferenceEqualityComparer.Instance);
            foreach (FigureDraft figure in scene.Figures)
            {
                done.UnionWith(figure.Images);
                done.UnionWith(figure.Paths);
            }

            PageImage? backgroundImage = Background(done);

            // Text first: it tells which drawn bars are underlines and strikes, which then are not drawn again.
            List<XElement> text = Text();

            List<(long Order, Func<XElement?> Make)> painted = [];
            HashSet<PageShading> inFigures = new(ReferenceEqualityComparer.Instance);
            List<(FigureDraft Figure, List<PageShading> Shadings, long Order, int Parts)> figures = [];
            foreach (FigureDraft figure in scene.Figures)
            {
                List<PageShading> shadings = [.. Content.Shadings.Where(s => !inFigures.Contains(s) && figure.Box.Contains(s.Bounds.CenterX, s.Bounds.CenterY))];
                inFigures.UnionWith(shadings);
                if (figure.Images.Count == 1 && figure.Paths.Count == 0 && shadings.Count == 0 && ReferenceEquals(figure.Images[0], backgroundImage))
                {
                    continue;
                }

                long order = figure.Images.Cast<object>().Concat(figure.Paths).Concat(shadings).Select(Op).DefaultIfEmpty(int.MaxValue - 1).Min();
                figures.Add((figure, shadings, order, figure.Paths.Count + figure.Images.Count + shadings.Count));
            }

            List<PageImage> images = [.. Content.Images.Where(i => !done.Contains(i) && !i.Shown.IsEmpty)];
            List<SceneShape> shapes = [.. scene.Shapes.Where(s => !done.Contains(s.Path) && !usedDecorations.Contains(s) && !absorbed.Contains(s))];
            List<PageShading> loose = [.. Content.Shadings.Where(s => !inFigures.Contains(s))];

            // At most MaxSlideShapes shapes a slide: the largest figures become pictures first; when the shapes outside
            // figures alone are too many, the page's drawings are one picture under the rest.
            int budget = MaxSlideShapes - text.Sum(Count) - images.Count;
            HashSet<FigureDraft> pictured = new(ReferenceEqualityComparer.Instance);
            int Planned(int parts) => parts <= options.MaxFigureShapes ? parts : 1;
            bool collapse = shapes.Count + loose.Count > 1 && shapes.Count + loose.Count + figures.Count > budget;
            int needed = (collapse ? 1 : shapes.Count + loose.Count) + figures.Sum(f => Planned(f.Parts));
            foreach ((FigureDraft figure, _, _, int parts) in figures.OrderByDescending(f => f.Parts))
            {
                if (needed <= budget || parts <= 1)
                {
                    break;
                }

                if (Planned(parts) > 1)
                {
                    pictured.Add(figure);
                    needed -= parts - 1;
                }
            }

            foreach ((FigureDraft figure, List<PageShading> shadings, long order, _) in figures)
            {
                bool picture = pictured.Contains(figure);
                painted.Add((order, () => Figure(figure, shadings, picture)));
            }

            foreach (PageImage image in images)
            {
                painted.Add((Op(image), () => Image(image)));
            }

            if (collapse)
            {
                warnings.Add(ConversionWarningKind.LayoutApproximated, "Slides of more shapes than PowerPoint handles well had their drawings kept as one picture.");
                painted.Add((-1, () => Region(Content.Bounds, "Drawing")));
            }
            else
            {
                foreach (SceneShape shape in shapes)
                {
                    painted.Add((Op(shape.Path), () => Shape(shape)));
                }

                foreach (PageShading shading in loose)
                {
                    painted.Add((Op(shading), () => Shading(shading)));
                }
            }

            // A stable sort: things painted at one operation (or none) keep the order they were listed in.
            foreach ((long _, Func<XElement?> make) in painted.OrderBy(p => p.Order))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (make() is XElement element)
                {
                    tree.Add(element);
                }
            }

            tree.Add(text);
            slide.Xml.MarkChanged();
        }

        /// <summary>The shapes an element of the shape tree is: a group counts the shapes in it.</summary>
        private static int Count(XElement element) =>
            element.Name == P + "grpSp" ? element.Elements().Where(e => e.Name != P + "nvGrpSpPr" && e.Name != P + "grpSpPr").Sum(Count) : 1;

        private long Op(object item) => Content.Operations.TryGetValue(item, out int op) ? op : int.MaxValue;

        private uint NewId() => nextId++;

        private string NewRelationship()
        {
            string id;
            do
            {
                id = "rId" + PptxNames.Text(nextRelationship++);
            }
            while (!usedRelationships.Add(id));
            return id;
        }

        private long X(double x) => (long)Math.Round(left + (x * emus));

        private long Y(double y) => (long)Math.Round(top + (y * emus));

        private long Length(double points) => (long)Math.Round(points * emus);

        /// <summary>
        /// The page's colour and its full-page image (a scan, or an image painted first over the whole page) as the slide's
        /// background; returns the image used, which is not placed again.
        /// </summary>
        private PageImage? Background(HashSet<object> done)
        {
            XElement? fill = null;
            if (scene.Background is { Fill: Rgba8 colour } shape)
            {
                done.Add(shape.Path);
                fill = SolidFill(colour);
            }

            PageImage? image = scene.Scan is { } scan && Upright(scan) ? scan : FullPage();
            if (image is not null && Stored(Match(image)) is byte[] bytes && Media(bytes) is string rid)
            {
                done.Add(image);
                SlideSize size = deck.SlideSize;
                double x0 = X(image.Bounds.Left), y0 = Y(image.Bounds.Top), x1 = X(image.Bounds.Right), y1 = Y(image.Bounds.Bottom);
                fill = new XElement(A + "blipFill", new XAttribute("dpi", "0"), new XAttribute("rotWithShape", "1"),
                    new XElement(A + "blip", new XAttribute(R + "embed", rid)),
                    new XElement(A + "srcRect"),
                    new XElement(A + "stretch", new XElement(A + "fillRect",
                        Share("l", x0, size.Width), Share("t", y0, size.Height), Share("r", size.Width - x1, size.Width), Share("b", size.Height - y1, size.Height))));
            }
            else
            {
                image = null;
            }

            if (fill is not null)
            {
                tree.Parent!.AddFirst(new XElement(P + "bg", new XElement(P + "bgPr", fill, new XElement(A + "effectLst"))));
            }

            return image;

            static XAttribute? Share(string name, double part, double whole)
            {
                long value = (long)Math.Round(part / whole * 100000);
                return value == 0 ? null : new XAttribute(name, PptxNames.Text(value));
            }
        }

        /// <summary>An upright image over the whole page painted before anything but the page's colour, or null.</summary>
        private PageImage? FullPage()
        {
            PageImage? first = null;
            foreach (PageImage image in Content.Images)
            {
                PageBox b = image.Bounds;
                if (Upright(image) && b.Left <= 2 && b.Top <= 2 && b.Right >= Content.Width - 2 && b.Bottom >= Content.Height - 2
                    && (first is null || Op(image) < Op(first)))
                {
                    first = image;
                }
            }

            if (first is null)
            {
                return null;
            }

            long order = Op(first);
            foreach (SceneShape shape in scene.Shapes)
            {
                if (shape.Role != SceneShapeRole.Background && Op(shape.Path) < order)
                {
                    return null;
                }
            }

            return Content.Images.Any(i => !ReferenceEquals(i, first) && Op(i) < order) ? null : first;
        }

        /// <summary>The stored image a placed one draws, or null for an inline image or one the page's resources do not hold.</summary>
        private PdfImage? Match(PageImage image)
        {
            if (!placedRead)
            {
                placed = PdfLayoutAnalyzer.Placed(pdf.Pages[Content.Index]);
                placedRead = true;
            }

            return PdfLayoutAnalyzer.Match(image, placed, Content);
        }

        /// <summary>The relationship id of the media part holding <paramref name="bytes"/>; null for bytes PowerPoint cannot show.</summary>
        private string? Media(byte[] bytes)
        {
            string part;
            try
            {
                part = SlideShapeCollection.MediaPart(package, bytes).PartName;
            }
            catch (ArgumentException)
            {
                warnings.Add(ConversionWarningKind.PictureDropped, "An image in a format PowerPoint does not show was left out.");
                return null;
            }

            if (!media.TryGetValue(part, out string? rid))
            {
                rid = NewRelationship();
                package.AddRelationship(slide.PartName, PptxNames.ImageRelationship, part, rid, external: false);
                media[part] = rid;
            }

            return rid;
        }

        /// <summary>A shading painted outside figures: a shape with a gradient fill where one holds it, else a picture of its region.</summary>
        private XElement? Shading(PageShading shading)
        {
            (bool ok, XElement? shape) = Shaded(shading);
            if (ok)
            {
                return shape;
            }

            warnings.Add(ConversionWarningKind.LayoutApproximated, "Shadings were kept as pictures.");
            return Region(shading.Bounds, "Shading");
        }

        /// <summary>A placed image: its stored bytes turned and flipped as drawn, cropped to the page when upright; else the page drawn over it.</summary>
        private XElement? Image(PageImage image, string? description = null, PageBox? clip = null)
        {
            if (!Placeable(image.Bounds))
            {
                return null;
            }

            if (Stored(Match(image)) is not byte[] bytes)
            {
                return Region(image.Bounds, "Picture", description);
            }

            IReadOnlyList<PdfPoint> c = image.Corners;
            if (!Upright(image))
            {
                return Picture(bytes, c[0], c[1], c[3], "Picture", description);
            }

            PageBox box = image.Bounds, visible = box.Intersect(Content.Bounds);
            if (clip is PageBox cut)
            {
                visible = visible.Intersect(cut);
            }

            if (visible.IsEmpty || visible.Width < 0.01 || visible.Height < 0.01)
            {
                return null;
            }

            (long l, long t, long r, long b) crop = (Part(visible.Left - box.Left, box.Width), Part(visible.Top - box.Top, box.Height),
                Part(box.Right - visible.Right, box.Width), Part(box.Bottom - visible.Bottom, box.Height));
            return Picture(bytes, new PdfPoint(visible.Left, visible.Top), new PdfPoint(visible.Right, visible.Top), new PdfPoint(visible.Left, visible.Bottom),
                "Picture", description, crop);

            static long Part(double part, double whole) => (long)Math.Round(part / whole * 100000);
        }

        /// <summary>The page drawn over <paramref name="box"/>, without its text and annotations, as a picture there.</summary>
        private XElement? Region(PageBox box, string name, string? description = null)
        {
            box = box.Intersect(Content.Bounds);
            if (!Placeable(box) || box.Width < 0.5 || box.Height < 0.5)
            {
                return null;
            }

            double dpi = Math.Min(options.FigureResolution, 72 * Math.Sqrt(MaxPicturePixels / (box.Width * box.Height)));
            double scale = dpi / 72;
            byte[] bytes;
            try
            {
                using Raster<Rgba8> raster = pdf.Pages[Content.Index].Render(new PdfRenderOptions
                {
                    Dpi = dpi,
                    Region = new RectF((float)(box.Left * scale), (float)(box.Top * scale), (float)(box.Width * scale), (float)(box.Height * scale)),
                    Annotations = PdfAnnotationRendering.None,
                    DrawText = false,
                }, cancellationToken);
                bytes = Png(raster);
            }
            catch (Exception e) when (e is PdfException or ArgumentException or InvalidDataException or NotSupportedException or EgamiException)
            {
                warnings.Add(ConversionWarningKind.PictureDropped, "A part of a page that could not be drawn was left out.");
                return null;
            }

            return Picture(bytes, new PdfPoint(box.Left, box.Top), new PdfPoint(box.Right, box.Top), new PdfPoint(box.Left, box.Bottom), name, description);
        }

        /// <summary>
        /// A picture whose top left, top right and bottom left corners are at the given page points: turned to its top edge,
        /// flipped when its sides run the other way round, cropped by <paramref name="crop"/> (thousandths of a percent).
        /// </summary>
        private XElement? Picture(byte[] bytes, PdfPoint topLeft, PdfPoint topRight, PdfPoint bottomLeft, string name, string? description = null,
            (long Left, long Top, long Right, long Bottom)? crop = null)
        {
            double tlx = left + (topLeft.X * emus), tly = top + (topLeft.Y * emus);
            double ax = (topRight.X - topLeft.X) * emus, ay = (topRight.Y - topLeft.Y) * emus;
            double bx = (bottomLeft.X - topLeft.X) * emus, by = (bottomLeft.Y - topLeft.Y) * emus;
            double width = Math.Sqrt((ax * ax) + (ay * ay)), height = Math.Sqrt((bx * bx) + (by * by));
            if (!double.IsFinite(width) || !double.IsFinite(height) || width < 1 || height < 1 || Media(bytes) is not string rid)
            {
                return null;
            }

            double cx = tlx + ((ax + bx) / 2), cy = tly + ((ay + by) / 2);
            double rotation = Degrees(ax, ay);
            bool flip = (ax * by) - (ay * bx) < 0;
            uint id = NewId();
            XElement properties = new(P + "cNvPr", new XAttribute("id", PptxNames.Text(id)), new XAttribute("name", name + " " + PptxNames.Text(id - 1)));
            if (description is { Length: > 0 })
            {
                properties.Add(new XAttribute("descr", Clean(description)));
            }

            XElement fill = new(P + "blipFill", new XElement(A + "blip", new XAttribute(R + "embed", rid)));
            if (crop is { } c && (c.Left, c.Top, c.Right, c.Bottom) != (0, 0, 0, 0))
            {
                fill.Add(new XElement(A + "srcRect", Attribute("l", c.Left), Attribute("t", c.Top), Attribute("r", c.Right), Attribute("b", c.Bottom)));
            }

            fill.Add(new XElement(A + "stretch", new XElement(A + "fillRect")));
            return new XElement(P + "pic",
                new XElement(P + "nvPicPr", properties, new XElement(P + "cNvPicPr", new XElement(A + "picLocks", new XAttribute("noChangeAspect", "1"))), new XElement(P + "nvPr")),
                fill,
                new XElement(P + "spPr", Transform(cx, cy, width, height, rotation, false, flip), Preset("rect")));
        }

        /// <summary>
        /// A painted path outside figures: as the drawing rules make it (dashes, caps, joins, alpha, gradients, clips) where
        /// they can, else as a plain shape of its colours.
        /// </summary>
        private XElement? Shape(SceneShape shape)
        {
            if (shape.Kind != SceneShapeKind.RoundedRectangle && Path(shape.Path) is (true, XElement drawn))
            {
                return drawn;
            }

            return Plain(shape);
        }

        /// <summary>A painted path as a shape: a preset for a rectangle, rounded rectangle, ellipse or line, a freeform otherwise.</summary>
        private XElement? Plain(SceneShape shape)
        {
            PageBox b = shape.Bounds;
            if (!double.IsFinite(b.Left) || !double.IsFinite(b.Top) || !double.IsFinite(b.Right) || !double.IsFinite(b.Bottom) || b.Width > 20000 || b.Height > 20000
                || b.IsEmpty)
            {
                return null;
            }

            if ((shape.Filled && shape.Fill is null) || (shape.Stroked && shape.Stroke is null))
            {
                // A pattern or shading fills it, which a shape cannot hold: the page drawn there instead.
                warnings.Add(ConversionWarningKind.LayoutApproximated, "Pattern fills were kept as pictures.");
                return Region(shape.Bounds, "Picture");
            }

            if (shape.Fill is null && shape.Stroke is null)
            {
                return null;
            }

            if (shape.Filled && shape.Path.Paint is { EvenOdd: false } && Overlapping(shape.Path.Segments))
            {
                // PowerPoint fills subpaths by the even-odd rule, which would leave a hole where the nonzero rule fills.
                warnings.Add(ConversionWarningKind.LayoutApproximated, "Shapes PowerPoint would fill otherwise were kept as pictures.");
                return Region(shape.Bounds, "Picture");
            }

            double x0 = left + (b.Left * emus), y0 = top + (b.Top * emus), w = b.Width * emus, h = b.Height * emus;
            XElement geometry;
            bool flipV = false;
            Rgba8? fill = shape.Fill, stroke = shape.Stroke;
            double lineWidth = shape.LineWidth;
            switch (shape.Kind)
            {
                case SceneShapeKind.Rectangle:
                    geometry = Preset("rect");
                    break;
                case SceneShapeKind.RoundedRectangle:
                    long adjust = Math.Clamp((long)Math.Round(shape.CornerRadius / Math.Max(Math.Min(b.Width, b.Height), 1e-6) * 100000), 0, 50000);
                    geometry = new XElement(A + "prstGeom", new XAttribute("prst", "roundRect"),
                        new XElement(A + "avLst", new XElement(A + "gd", new XAttribute("name", "adj"), new XAttribute("fmla", "val " + PptxNames.Text(adjust)))));
                    break;
                case SceneShapeKind.Ellipse:
                    geometry = Preset("ellipse");
                    break;
                case SceneShapeKind.Line:
                    geometry = Preset("line");
                    flipV = (shape.End.X - shape.Start.X) * (shape.End.Y - shape.Start.Y) < 0;
                    if (stroke is null)
                    {
                        // A filled rectangle with no width or height: a line in its colour, as thin as can be seen.
                        stroke = fill;
                        lineWidth = 0;
                    }

                    fill = null;
                    break;
                default:
                    geometry = Freeform(shape.Path.Segments, b, w, h, shape.Filled);
                    break;
            }

            uint id = NewId();
            XElement spPr = new(P + "spPr", Transform(x0 + (w / 2), y0 + (h / 2), w, h, 0, false, flipV), geometry,
                fill is Rgba8 f ? SolidFill(f) : new XElement(A + "noFill"),
                stroke is Rgba8 s
                    ? new XElement(A + "ln", new XAttribute("w", PptxNames.Text(Math.Max(Length(Math.Max(lineWidth, 0.5)), 1))), SolidFill(s))
                    : new XElement(A + "ln", new XElement(A + "noFill")));
            return new XElement(P + "sp",
                new XElement(P + "nvSpPr", new XElement(P + "cNvPr", new XAttribute("id", PptxNames.Text(id)), new XAttribute("name", "Freeform " + PptxNames.Text(id - 1))),
                    new XElement(P + "cNvSpPr"), new XElement(P + "nvPr")),
                spPr);
        }

        /// <summary>A path's segments as DrawingML's <c>a:custGeom</c>, in EMUs from its box's top left.</summary>
        private XElement Freeform(IReadOnlyList<PdfPathSegment> segments, PageBox box, double width, double height, bool filled)
        {
            long w = Math.Max(1, (long)Math.Round(width)), h = Math.Max(1, (long)Math.Round(height));
            XElement drawn = new(A + "path", new XAttribute("w", PptxNames.Text(w)), new XAttribute("h", PptxNames.Text(h)));
            if (!filled)
            {
                drawn.Add(new XAttribute("fill", "none"));
            }

            bool open = false;
            foreach (PdfPathSegment segment in segments)
            {
                switch (segment.Verb)
                {
                    case PdfPathVerb.MoveTo:
                        drawn.Add(new XElement(A + "moveTo", Point(segment.Point)));
                        open = true;
                        break;
                    case PdfPathVerb.LineTo:
                        drawn.Add(new XElement(A + (open ? "lnTo" : "moveTo"), Point(segment.Point)));
                        open = true;
                        break;
                    case PdfPathVerb.CurveTo:
                        if (!open)
                        {
                            drawn.Add(new XElement(A + "moveTo", Point(segment.Control1)));
                        }

                        drawn.Add(new XElement(A + "cubicBezTo", Point(segment.Control1), Point(segment.Control2), Point(segment.Point)));
                        open = true;
                        break;
                    case PdfPathVerb.Close:
                        if (open)
                        {
                            drawn.Add(new XElement(A + "close"));
                        }

                        break;
                }
            }

            return new XElement(A + "custGeom", new XElement(A + "avLst"), new XElement(A + "gdLst"), new XElement(A + "ahLst"), new XElement(A + "cxnLst"),
                new XElement(A + "rect", new XAttribute("l", "0"), new XAttribute("t", "0"), new XAttribute("r", "r"), new XAttribute("b", "b")),
                new XElement(A + "pathLst", drawn));

            XElement Point(PdfPoint p) => new(A + "pt",
                new XAttribute("x", PptxNames.Text(Math.Clamp((long)Math.Round((p.X - box.Left) * emus), 0, w))),
                new XAttribute("y", PptxNames.Text(Math.Clamp((long)Math.Round((p.Y - box.Top) * emus), 0, h))));
        }

        /// <summary>An <c>a:xfrm</c> for a box of <paramref name="width"/> by <paramref name="height"/> EMUs centred at (<paramref name="cx"/>, <paramref name="cy"/>), turned clockwise by <paramref name="rotation"/> degrees.</summary>
        private static XElement Transform(double cx, double cy, double width, double height, double rotation, bool flipH, bool flipV)
        {
            long w = (long)Math.Round(width), h = (long)Math.Round(height);
            long x = (long)Math.Round(cx - (width / 2)), y = (long)Math.Round(cy - (height / 2));
            long rot = (long)Math.Round(rotation * 60000) % 21_600_000;
            XElement xfrm = new(A + "xfrm");
            xfrm.SetAttributeValue("rot", rot == 0 ? null : PptxNames.Text(rot));
            xfrm.SetAttributeValue("flipH", flipH ? "1" : null);
            xfrm.SetAttributeValue("flipV", flipV ? "1" : null);
            xfrm.Add(
                new XElement(A + "off", new XAttribute("x", PptxNames.Text(x)), new XAttribute("y", PptxNames.Text(y))),
                new XElement(A + "ext", new XAttribute("cx", PptxNames.Text(Math.Max(w, 0))), new XAttribute("cy", PptxNames.Text(Math.Max(h, 0)))));
            return xfrm;
        }

        /// <summary>The clockwise angle of a direction in degrees, from 0 up to 360, with near-level directions taken as level.</summary>
        private static double Degrees(double dx, double dy)
        {
            double degrees = Math.Atan2(dy, dx) * 180 / Math.PI;
            if (degrees < 0)
            {
                degrees += 360;
            }

            return Math.Abs(degrees) < 0.01 || Math.Abs(degrees - 360) < 0.01 ? 0 : degrees;
        }

        private static XElement Preset(string name) => new(A + "prstGeom", new XAttribute("prst", name), new XElement(A + "avLst"));

        private static XAttribute? Attribute(string name, long value) => value == 0 ? null : new XAttribute(name, PptxNames.Text(value));
    }
}
