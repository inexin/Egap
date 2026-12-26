using System.Numerics;
using System.Xml.Linq;

using Egami.Drawing;
using Egami.Pixels;

using Egap.Documents;
using Egap.Documents.DrawingML;
using Egap.Documents.Layout;
using Egap.Presentations.Pptx;

namespace Egap.Presentations.Drawing;

/// <summary>
/// Draws one slide, layout or master (or a notes page) onto a canvas in points: its background as the slide, layout or master
/// gives it, the master's and layout's own shapes where <c>showMasterSp</c> lets them show, then the page's shapes back to front.
/// Shapes are painted by Egap.Documents' DrawingML shape engine; text by <see cref="TextEngine"/>, with the placeholder,
/// master and presentation text styles it inherits.
/// </summary>
internal sealed partial class SlideRenderer
{
    private static readonly XNamespace A = PptxNames.A;
    private static readonly XNamespace P = PptxNames.P;

    private readonly SlideBase target;
    private readonly Canvas canvas;
    private readonly Presentation presentation;
    private readonly Dictionary<string, ShapePaintContext> contexts = new(StringComparer.Ordinal);
    private readonly SlideBase? layout;
    private readonly SlideBase? master;
    private readonly PackagePart? themePart;
    private Matrix3x2 pageMatrix = Matrix3x2.Identity;
    private readonly SlideRenderOptions options;
    private readonly IDrawObserver? observer;
    private readonly Slide? slideFor;
    private (RectF Box, Matrix3x2 Matrix)? groupArea;

    public SlideRenderer(SlideBase target, Canvas canvas, SlideRenderOptions options)
    {
        this.target = target;
        this.canvas = canvas;
        this.options = options;
        observer = options.Observer;
        presentation = target.Presentation;
        slideFor = options.SlideFor ?? (target as NotesSlide)?.Slide;
        (layout, master) = target switch
        {
            Slide slide => ((SlideBase?)slide.Layout, (SlideBase?)slide.Layout?.Master),
            SlideLayout own => ((SlideBase?)null, (SlideBase?)own.Master),
            NotesSlide notes => ((SlideBase?)null, (SlideBase?)notes.Master),
            _ => ((SlideBase?)null, (SlideBase?)null),
        };

        SlideBase themeOwner = master ?? target;
        themePart = presentation.Package.Related(themeOwner.PartName, PptxNames.ThemeRelationship);
        Theme = presentation.RenderCache.Theme(themePart, target.ColorMap);
        Fonts = presentation.RenderCache.Fonts(options.Fonts);
        Fields = new FieldValues(target is Slide s ? SlideNumber(s) : slideFor is not null ? SlideNumber(slideFor) : options.PageNumber, options.Date ?? DateTime.Now);
    }

    /// <summary>The theme with the page's colour map applied.</summary>
    public Theme Theme { get; }

    /// <summary>The font chain.</summary>
    public SlideFonts Fonts { get; }

    /// <summary>What fields show on this page.</summary>
    public FieldValues Fields { get; }

    public void Draw()
    {
        (double width, double height) = target.SizePoints;
        RectF page = new(0, 0, (float)width, (float)height);
        pageMatrix = canvas.Matrix;
        contexts.Clear();
        int saved = canvas.Save();
        try
        {
            canvas.ClipRect(page);
            observer?.BeginDecoration();
            DrawBackground(page);

            bool showMaster = Shows(target) && (target is not Slide || layout is null || Shows(layout));
            if (showMaster && master is not null && master != target)
            {
                DrawTree(master.Shapes, Points, null, inheritedOnly: true);
            }

            if (layout is not null && Shows(target))
            {
                DrawTree(layout.Shapes, Points, null, inheritedOnly: true);
            }

            observer?.End();
            DrawTree(target.Shapes, Points, null, inheritedOnly: false, top: true);
        }
        finally
        {
            canvas.RestoreToCount(saved);
        }
    }

    /// <summary>A slide's number as its fields show it: its place in the show plus the presentation's first number, less one.</summary>
    private int SlideNumber(Slide slide)
    {
        int first = (int)(PptxNames.Long(presentation.Main.Root, "firstSlideNum") ?? 1);
        int index = presentation.Slides.IndexOf(slide);
        return index < 0 ? first : first + index;
    }

    /// <summary>Whether a page lets the shapes of the master (and for a slide, the layout) behind it show (<c>showMasterSp</c>).</summary>
    private static bool Shows(SlideBase page) => PptxNames.Bool(page.Xml.Root, "showMasterSp", fallback: true);

    /// <summary>
    /// Whether a shape stays out of a notes page drawn from the notes master for a slide without notes: the master's notes
    /// placeholder, whose text only prompts for notes.
    /// </summary>
    private bool NotesPrompt(SlideShape shape) =>
        target is NotesMaster && slideFor is not null && shape.Owner == target && shape.Placeholder?.Type == PlaceholderType.Body;

    private static RectF Points(double x, double y, double width, double height) =>
        new((float)(x / ShapeTransform.EmusPerPoint), (float)(y / ShapeTransform.EmusPerPoint), (float)(width / ShapeTransform.EmusPerPoint), (float)(height / ShapeTransform.EmusPerPoint));

    private void DrawBackground(RectF page)
    {
        XElement? bg = Background(target) ?? (layout is null ? null : Background(layout)) ?? (master is null ? null : Background(master));
        if (bg is null)
        {
            return;
        }

        string owner = bg.Document == target.Xml.Root.Document ? target.PartName
            : layout is not null && bg.Document == layout.Xml.Root.Document ? layout.PartName
            : master?.PartName ?? target.PartName;

        if (bg.Element(P + "bgPr") is { } properties)
        {
            if (properties.Elements().FirstOrDefault(DrawingFills.IsFill) is { } fill)
            {
                Fill(page, fill, null, owner);
            }
        }
        else if (bg.Element(P + "bgRef") is { } reference)
        {
            Rgba8? color = DrawingColors.Resolve(reference, Theme, null);
            int index = (int)(PptxNames.Long(reference, "idx") ?? 0);
            XElement? scheme = Theme.FormatScheme;
            XElement? fill = index switch
            {
                >= 1001 => scheme?.Element(A + "bgFillStyleLst")?.Elements().ElementAtOrDefault(index - 1001),
                > 0 => scheme?.Element(A + "fillStyleLst")?.Elements().ElementAtOrDefault(index - 1),
                _ => null,
            };
            if (fill is not null)
            {
                // A picture in the theme's background styles is the theme part's.
                Fill(page, fill, color, themePart?.Name ?? owner);
            }
            else if (color is { } plain)
            {
                canvas.FillRect(page, plain);
            }
        }

        static XElement? Background(SlideBase page) => page.Xml.Root.Element(P + "cSld")?.Element(P + "bg");
    }

    private void Fill(RectF rect, XElement fill, Rgba8? placeholder, string owner)
    {
        // A plain colour fills the page as a rectangle, the quickest way; the other fills go as a shape's own fill.
        if (fill.Name == A + "solidFill")
        {
            if (DrawingColors.Resolve(fill, Theme, placeholder) is { } color)
            {
                canvas.FillRect(rect, color);
            }

            return;
        }

        ShapePainter.FillArea(canvas, Egami.Drawing.Path.Rect(rect), fill, placeholder, Context(owner));
    }

    /// <summary>
    /// The part a shape's picture fill names its picture from: the one whose properties set the fill (a layout's or master's
    /// for an inherited one), or the theme's for a picture among its fill styles.
    /// </summary>
    private string FillOwner(ShapeLook look, SlideShape shape) => look.FillPart
        ?? (themePart is not null && look.Style is not null && ShapePainter.FillOf(look.Properties, look.Style, Theme).Item1?.Name == A + "blipFill"
            ? themePart.Name : shape.Owner.PartName);

    /// <summary>The picture relationship <paramref name="id"/> of part <paramref name="owner"/> names, or null.</summary>
    private BlipImage? Picture(string owner, string id) =>
        presentation.Package.Target(owner, id) is { } part ? presentation.RenderCache.Picture(part) : null;

    private ShapePaintContext Context(string owner)
    {
        if (!contexts.TryGetValue(owner, out ShapePaintContext? context))
        {
            context = new ShapePaintContext(Theme, (c, id, rect) => Picture(owner, id)?.Draw(c, rect, null, Theme), Fonts.Provider, id => Picture(owner, id), pageMatrix);
            contexts[owner] = context;
        }

        return context;
    }

    /// <summary>
    /// Draws shapes back to front, each placed by <paramref name="place"/> from its EMU offset and size. With
    /// <paramref name="inheritedOnly"/>, a master's or layout's placeholders are left out: on a slide they only lend their looks.
    /// </summary>
    private void DrawTree(SlideShapeCollection shapes, Func<double, double, double, double, RectF> place, XElement? groupFill, bool inheritedOnly, bool top = false)
    {
        foreach (SlideShape shape in shapes)
        {
            if (shape.Hidden || (inheritedOnly && shape.PlaceholderElement is not null) || HiddenByHeaderFooter(shape) || NotesPrompt(shape))
            {
                continue;
            }

            if (top && observer is not null)
            {
                observer.BeginShape(shape);
                try
                {
                    DrawOne(shape, place, groupFill);
                }
                finally
                {
                    observer.End();
                }
            }
            else
            {
                DrawOne(shape, place, groupFill);
            }
        }
    }

    private void DrawOne(SlideShape shape, Func<double, double, double, double, RectF> place, XElement? groupFill)
    {
        switch (shape)
        {
            case GroupShape group:
                DrawGroup(group, place, groupFill);
                break;
            case PictureShape picture:
                DrawPicture(picture, place);
                break;
            case GraphicFrame frame:
                DrawFrame(frame, place);
                break;
            case InkShape ink:
                DrawInk(ink, place);
                break;
            default:
                DrawShape(shape, place, groupFill);
                break;
        }
    }

    /// <summary>
    /// Whether a date, footer, slide number or header placeholder is switched off on the layout or master drawn, by its
    /// header and footer flags (<c>p:hf</c>). A slide shows the ones it has.
    /// </summary>
    private bool HiddenByHeaderFooter(SlideShape shape)
    {
        if (target is Slide || shape.Owner != target || shape.PlaceholderElement is not { } ph)
        {
            return false;
        }

        XElement? flags = target.Xml.Root.Element(P + "hf") ?? master?.Xml.Root.Element(P + "hf");
        if (flags is null)
        {
            return false;
        }

        string? flag = (string?)ph.Attribute("type") switch
        {
            "dt" => "dt",
            "ftr" => "ftr",
            "sldNum" => "sldNum",
            "hdr" => "hdr",
            _ => null,
        };
        return flag is not null && !PptxNames.Bool(flags, flag, fallback: true);
    }

    private void DrawGroup(GroupShape group, Func<double, double, double, double, RectF> place, XElement? outerFill)
    {
        XElement? properties = group.Element.Element(P + "grpSpPr");
        XElement? xfrm = properties?.Element(A + "xfrm");
        if (Offset(xfrm, "off", "ext") is not { } box || (box is { Width: 0, Height: 0 } && Offset(xfrm, "chOff", "chExt") is null or { Width: 0, Height: 0 }))
        {
            // A group without a transform (or one of no size at all) leaves its shapes where they say they are.
            XElement? own = properties?.Elements().FirstOrDefault(DrawingFills.IsFill);
            DrawTree(group.Shapes, place, own is null || own.Name == A + "grpFill" ? outerFill : own, inheritedOnly: false);
            return;
        }

        RectF rect = place(box.X, box.Y, box.Width, box.Height);
        ReportLink(group, rect);
        XElement? fill = properties!.Elements().FirstOrDefault(DrawingFills.IsFill);
        if (fill?.Name == A + "grpFill")
        {
            fill = outerFill;
        }

        (double X, double Y, double Width, double Height) child = Offset(xfrm, "chOff", "chExt") is { Width: > 0, Height: > 0 } given ? given : box;
        double sx = child.Width > 0 ? rect.Width / child.Width : 0;
        double sy = child.Height > 0 ? rect.Height / child.Height : 0;
        int saved = canvas.Save();
        try
        {
            ShapePainter.Transform(canvas, rect, xfrm);
            (RectF, Matrix3x2)? outerArea = groupArea;
            if (fill is not null && fill != outerFill)
            {
                groupArea = (rect, canvas.Matrix);
            }

            // The group's children are in its child coordinates, mapped onto its box; their own sizes, lines and text are not scaled.
            RectF Inner(double x, double y, double width, double height) =>
                new((float)(rect.X + ((x - child.X) * sx)), (float)(rect.Y + ((y - child.Y) * sy)), (float)(width * sx), (float)(height * sy));
            DrawTree(group.Shapes, Inner, fill, inheritedOnly: false);
            groupArea = outerArea;
        }
        finally
        {
            canvas.RestoreToCount(saved);
        }
    }

    private void DrawShape(SlideShape shape, Func<double, double, double, double, RectF> place, XElement? groupFill)
    {
        ShapeLook look = ShapeLook.Of(shape);
        if (Offset(look.Properties.Element(A + "xfrm"), "off", "ext") is not { } box)
        {
            return;
        }

        RectF rect = place(box.X, box.Y, box.Width, box.Height);
        ReportLink(shape, rect);
        ShapePaintContext context = Context(FillOwner(look, shape));
        if (groupFill is not null && groupArea is { } area)
        {
            context = context with { Group = area };
        }

        if (slideFor is not null && shape.Placeholder?.Type == PlaceholderType.SlideImage)
        {
            DrawSlideImage(slideFor, rect, look, context);
            return;
        }

        ShapePainter.Draw(canvas, rect, look.Properties, look.Style, context, groupFill);
        if (look.TextBodies.Count > 0 && shape is AutoShape)
        {
            DrawText(look, rect, shape.Owner.PartName);
        }
    }

    /// <summary>
    /// A notes page's slide image placeholder (<c>sldImg</c>): the slide drawn into it, as high as the placeholder and centred
    /// across, then the placeholder's own outline around the slide.
    /// </summary>
    private void DrawSlideImage(Slide slide, RectF rect, ShapeLook look, ShapePaintContext context)
    {
        observer?.BeginSlideImage(slide);
        try
        {
            (double width, double height) = slide.SizePoints;
            // PowerPoint scales the slide to the placeholder's height and centres it across, even where a wide slide then runs
            // past the placeholder's sides.
            float scale = (float)(rect.Height / Math.Max(height, 1e-6));
            RectF image = new(rect.X + ((rect.Width - (float)(width * scale)) / 2), rect.Y + ((rect.Height - (float)(height * scale)) / 2), (float)(width * scale), (float)(height * scale));
            DrawSlide(canvas, slide, image, options);
            XElement outline = new(look.Properties);
            outline.Elements().Where(DrawingFills.IsFill).Remove();
            outline.Add(new XElement(A + "noFill"));
            ShapePainter.Draw(canvas, image, outline, look.Style, context);
        }
        finally
        {
            observer?.End();
        }
    }

    /// <summary>Draws <paramref name="slide"/> scaled into <paramref name="area"/>, on white, as a notes page or handout shows it.</summary>
    internal static void DrawSlide(Canvas canvas, Slide slide, RectF area, SlideRenderOptions options)
    {
        (double width, double height) = slide.SizePoints;
        int saved = canvas.Save();
        try
        {
            canvas.FillRect(area, new Rgba8(255, 255, 255, 255));
            canvas.Translate(area.X, area.Y);
            canvas.Scale((float)(area.Width / Math.Max(width, 1e-6)), (float)(area.Height / Math.Max(height, 1e-6)));
            new SlideRenderer(slide, canvas, options.Nested()).Draw();
        }
        finally
        {
            canvas.RestoreToCount(saved);
        }
    }

    /// <summary>Tells the observer of a shape's own link (<c>p:cNvPr/a:hlinkClick</c>), over the shape's box.</summary>
    private void ReportLink(SlideShape shape, RectF rect)
    {
        if (observer is not null && shape.Properties?.Element(A + "hlinkClick") is { } link)
        {
            observer.Link(ToPage(rect, canvas.Matrix), link, shape.Owner.PartName);
        }
    }

    /// <summary>A rectangle in the canvas's current units as the page's points: the bounds of its corners, mapped.</summary>
    private RectF ToPage(RectF rect, Matrix3x2 matrix)
    {
        Matrix3x2 map = Matrix3x2.Invert(pageMatrix, out Matrix3x2 inverse) ? matrix * inverse : matrix;
        ReadOnlySpan<Vector2> corners = [new(rect.X, rect.Y), new(rect.X + rect.Width, rect.Y), new(rect.X, rect.Y + rect.Height), new(rect.X + rect.Width, rect.Y + rect.Height)];
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        foreach (Vector2 corner in corners)
        {
            Vector2 p = Vector2.Transform(corner, map);
            minX = Math.Min(minX, p.X);
            minY = Math.Min(minY, p.Y);
            maxX = Math.Max(maxX, p.X);
            maxY = Math.Max(maxY, p.Y);
        }

        return RectF.FromEdges(minX, minY, maxX, maxY);
    }

    private void DrawText(ShapeLook look, RectF box, string ownerPart)
    {
        XElement spPr = look.Properties;
        XElement? xfrm = spPr.Element(A + "xfrm");
        ShapeGeometry geometry = ShapeGeometry.Read(spPr) ?? ShapeGeometry.Preset("rect")!;
        RectF textRect = geometry.Layout(box.Width, box.Height, spPr.Element(A + "prstGeom")?.Element(A + "avLst")).TextRect;
        bool flipH = ShapePainter.Flag(xfrm, "flipH");
        bool flipV = ShapePainter.Flag(xfrm, "flipV");
        float x = flipH ? box.Width - textRect.X - textRect.Width : textRect.X;
        float y = flipV ? box.Height - textRect.Y - textRect.Height : textRect.Y;
        RectF rect = new(box.X + x, box.Y + y, textRect.Width, textRect.Height);

        double rotation = (PptxNames.Long(xfrm, "rot") ?? 0) / 60000.0;
        if (rotation != 0)
        {
            // The text rectangle turns with the shape about the shape's centre, the text itself about its own.
            Vector2 center = new(box.X + (box.Width / 2), box.Y + (box.Height / 2));
            Vector2 own = new(rect.X + (rect.Width / 2), rect.Y + (rect.Height / 2));
            Vector2 moved = Vector2.Transform(own - center, Matrix3x2.CreateRotation((float)(rotation * Math.PI / 180))) + center;
            rect = new RectF(moved.X - (rect.Width / 2), moved.Y - (rect.Height / 2), rect.Width, rect.Height);
        }

        // A vertically flipped shape turns its text upside down; text marked upright keeps level whatever the shape's turn.
        TextFrame frame = new(look, MasterTextStyle(look), presentation.Main.Root.Element(P + "defaultTextStyle"), Theme, Fonts, Fields)
        {
            Pictures = BulletPicture,
            Links = TextLinks(ownerPart),
        };
        if (frame.Upright)
        {
            rotation = 0;
        }
        else if (flipV)
        {
            rotation += 180;
        }

        DrawUnmirrored(rect, rotation, frame);
    }

    /// <summary>
    /// Draws text into <paramref name="rect"/>, turned by <paramref name="rotation"/> degrees. Where flipped groups around it
    /// mirror the canvas, the text is mirrored back about its own centre: PowerPoint mirrors the shapes and where they stand,
    /// never the letters, and a group flipped top to bottom turns its text upside down.
    /// </summary>
    private void DrawUnmirrored(RectF rect, double rotation, TextFrame frame)
    {
        if (canvas.Matrix.GetDeterminant() * pageMatrix.GetDeterminant() >= 0)
        {
            TextEngine.Draw(canvas, rect, rotation, frame);
            return;
        }

        Vector2 center = new(rect.X + (rect.Width / 2), rect.Y + (rect.Height / 2));
        int saved = canvas.Save();
        try
        {
            canvas.Translate(center.X, center.Y);
            canvas.Rotate((float)rotation);
            canvas.Scale(-1, 1);
            canvas.Translate(-center.X, -center.Y);
            TextEngine.Draw(canvas, rect, 0, frame);
        }
        finally
        {
            canvas.RestoreToCount(saved);
        }
    }

    /// <summary>Where the links of a text frame's runs are told: to the observer, as part <paramref name="ownerPart"/>'s.</summary>
    private Action<RectF, Matrix3x2, XElement>? TextLinks(string ownerPart) =>
        observer is null ? null : (area, matrix, link) => observer.Link(ToPage(area, matrix), link, ownerPart);

    /// <summary>A picture bullet's picture: the relationship is the part's that holds the bullet's element.</summary>
    private BlipImage? BulletPicture(XElement element, string id)
    {
        foreach (SlideBase? page in (ReadOnlySpan<SlideBase?>)[target, layout, master])
        {
            if (page is not null && element.Document == page.Xml.Root.Document)
            {
                return Picture(page.PartName, id);
            }
        }

        return null;
    }

    /// <summary>
    /// The master text style a placeholder's text starts from: the title, body or other style by its type. A shape that is not
    /// a placeholder takes none, going from its own list style straight to the presentation's default text style, as
    /// PowerPoint draws it.
    /// </summary>
    private XElement? MasterTextStyle(ShapeLook look)
    {
        XElement? root = master?.Xml.Root ?? (target is SlideMaster or NotesMaster ? target.Xml.Root : null);
        if (root is null || look.PlaceholderType is null)
        {
            return null;
        }

        if (root.Name == P + "notesMaster")
        {
            return root.Element(P + "notesStyle");
        }

        XElement? styles = root.Element(P + "txStyles");
        return look.PlaceholderType switch
        {
            "title" or "ctrTitle" => styles?.Element(P + "titleStyle"),
            "body" or "subTitle" or "obj" or "chart" or "tbl" or "clipArt" or "dgm" or "media" or "pic" => styles?.Element(P + "bodyStyle"),
            _ => styles?.Element(P + "otherStyle"),
        };
    }

    /// <summary>
    /// Draws a picture (<c>p:pic</c>) as a shape whose fill is its picture: cropped, stretched or tiled into its geometry, with its
    /// outline, effects and bevel as any shape has them.
    /// </summary>
    private void DrawPicture(PictureShape picture, Func<double, double, double, double, RectF> place)
    {
        ShapeLook look = ShapeLook.Of(picture);
        if (Offset(look.Properties.Element(A + "xfrm"), "off", "ext") is not { } box)
        {
            return;
        }

        RectF rect = place(box.X, box.Y, box.Width, box.Height);
        ReportLink(picture, rect);
        XElement properties = new(look.Properties);
        if (picture.Element.Element(P + "blipFill") is { } blipFill)
        {
            properties.Elements().Where(DrawingFills.IsFill).Remove();
            XElement fill = new(A + "blipFill", blipFill.Attributes(), blipFill.Elements());
            if ((properties.Element(A + "prstGeom") ?? properties.Element(A + "custGeom")) is { } geometry)
            {
                geometry.AddAfterSelf(fill);
            }
            else
            {
                properties.AddFirst(fill);
            }
        }

        ShapePainter.Draw(canvas, rect, properties, look.Style, Context(picture.Element.Element(P + "blipFill") is null ? FillOwner(look, picture) : picture.Owner.PartName));
    }

    /// <summary>
    /// Draws a graphic frame's content: a table, a chart, a SmartArt diagram, or an embedded object's picture. A frame whose
    /// content cannot be read stays empty.
    /// </summary>
    private void DrawFrame(GraphicFrame frame, Func<double, double, double, double, RectF> place)
    {
        if (Offset(frame.Element.Element(P + "xfrm"), "off", "ext") is not { } box)
        {
            return;
        }

        RectF rect = place(box.X, box.Y, box.Width, box.Height);
        ReportLink(frame, rect);
        switch (frame.Kind)
        {
            case GraphicFrameKind.Table when frame.Table is { } table:
                DrawTable(frame, table, rect);
                break;
            case GraphicFrameKind.Chart:
                DrawChart(frame, rect);
                break;
            case GraphicFrameKind.Diagram:
                DrawDiagram(frame, rect, (box.Width, box.Height));
                break;
        }
    }

    /// <summary>An <c>a:xfrm</c>'s offset and extent (or child offset and extent), in EMUs; null when either is missing.</summary>
    private static (double X, double Y, double Width, double Height)? Offset(XElement? xfrm, string offset, string extent)
    {
        XElement? off = xfrm?.Element(A + offset);
        XElement? ext = xfrm?.Element(A + extent);
        if (off is null || ext is null)
        {
            return null;
        }

        return (PptxNames.Long(off, "x") ?? 0, PptxNames.Long(off, "y") ?? 0, Math.Max(0, PptxNames.Long(ext, "cx") ?? 0), Math.Max(0, PptxNames.Long(ext, "cy") ?? 0));
    }
}
