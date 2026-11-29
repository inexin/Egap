using System.Xml.Linq;

using Egap.Documents.Charts;
using Egap.Presentations.Pptx;

namespace Egap.Presentations;

/// <summary>Filling a slide's placeholders: their text, or a picture, table or chart in their place.</summary>
public sealed partial class Slide
{
    /// <summary>
    /// The slide's placeholder of <paramref name="type"/> (and <paramref name="index"/>, when given): a title also finds a
    /// centred title, and a body a content placeholder, and the other way round. When the slide has none but its layout
    /// has one, the slide gets an empty one, as PowerPoint's Reset does, which shows the layout's prompt. Null when neither has one.
    /// </summary>
    public SlideShape? FindPlaceholder(PlaceholderType type, uint? index = null)
    {
        if (Find(Shapes) is { } own)
        {
            return own;
        }

        if (Layout is null || Find(Layout.Shapes) is not { } inherited || inherited.PlaceholderElement is not { } ph)
        {
            return null;
        }

        XElement copy = new(ph.Name, ph.Attributes().Where(a => a.Name.LocalName is "type" or "orient" or "sz" or "idx"));
        return Shapes.Append(new XElement(PptxNames.P + "sp",
            new XElement(PptxNames.P + "nvSpPr",
                new XElement(PptxNames.P + "cNvPr", new XAttribute("id", PptxNames.Text(NextShapeId())), new XAttribute("name", inherited.Name)),
                new XElement(PptxNames.P + "cNvSpPr", new XElement(PptxNames.A + "spLocks", new XAttribute("noGrp", "1"))),
                new XElement(PptxNames.P + "nvPr", copy)),
            new XElement(PptxNames.P + "spPr"),
            TextBody.NewElement("")));

        SlideShape? Find(SlideShapeCollection shapes) => shapes.FirstOrDefault(s => s.Placeholder is { } p && Matches(p.Type, type) && (index is null || p.Index == index));
    }

    /// <summary>
    /// Sets the text of the slide's placeholder of <paramref name="type"/> (found as <see cref="FindPlaceholder"/> finds it),
    /// keeping the look its layout gives it; paragraphs are split at <see cref="Documents.ControlChar.ParagraphBreak"/>.
    /// </summary>
    /// <returns>The placeholder.</returns>
    /// <exception cref="ArgumentNullException">The text is null.</exception>
    /// <exception cref="InvalidOperationException">Neither the slide nor its layout has such a placeholder, or it holds no text (a picture or table in its place).</exception>
    public AutoShape SetPlaceholderText(PlaceholderType type, string text, uint? index = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (FindPlaceholder(type, index) is not AutoShape { TextBody: { } body } shape)
        {
            throw new InvalidOperationException($"The slide has no {type} placeholder that holds text.");
        }

        body.Text = text;
        return shape;
    }

    /// <summary>
    /// Puts a picture of <paramref name="image"/> in <paramref name="placeholder"/>'s place, as PowerPoint does when you
    /// insert one into it: in a picture placeholder it fills the placeholder's box, cropped to its shape and taking its
    /// position from the layout; in another placeholder it fits inside the box, centred, as large as it can be. The picture
    /// keeps the placeholder's id, name and animations.
    /// </summary>
    /// <exception cref="ArgumentNullException">The placeholder is null.</exception>
    /// <exception cref="ArgumentException">The shape is not one of this slide's placeholders, or the bytes are not an image of a kind PowerPoint shows.</exception>
    public PictureShape FillPlaceholder(SlideShape placeholder, ReadOnlyMemory<byte> image)
    {
        XElement ph = Own(placeholder);
        (string partName, int width, int height) = SlideShapeCollection.MediaPart(Presentation.Package, image);
        string rid = Presentation.Package.AddRelationship(PartName, PptxNames.ImageRelationship, partName);
        ShapeTransform? box = placeholder.EffectiveTransform;
        XElement blipFill = new(PptxNames.P + "blipFill", new XElement(PptxNames.A + "blip", new XAttribute(PptxNames.R + "embed", rid)));
        XElement spPr = new(PptxNames.P + "spPr");
        if (placeholder.Placeholder?.Type == PlaceholderType.Picture || box is null)
        {
            // Cropped to fill the box: as much is cut from each side of the way that is too long.
            if (box is { Width: > 0, Height: > 0 } place && width > 0 && height > 0)
            {
                double image_ = width / (double)height, frame = place.Width / (double)place.Height;
                XElement crop = new(PptxNames.A + "srcRect");
                if (image_ > frame)
                {
                    long cut = (long)Math.Round((1 - (frame / image_)) / 2 * 100_000);
                    crop.SetAttributeValue("l", PptxNames.Text(cut));
                    crop.SetAttributeValue("r", PptxNames.Text(cut));
                }
                else if (image_ < frame)
                {
                    long cut = (long)Math.Round((1 - (image_ / frame)) / 2 * 100_000);
                    crop.SetAttributeValue("t", PptxNames.Text(cut));
                    crop.SetAttributeValue("b", PptxNames.Text(cut));
                }

                if (crop.HasAttributes)
                {
                    blipFill.Add(crop);
                }
            }

            if (placeholder.Transform is { } own)
            {
                spPr.Add(SlideShapeCollection.Xfrm(own));
            }
        }
        else
        {
            ShapeTransform place = box.Value;
            double scale = width <= 0 || height <= 0 ? 1 : Math.Min(place.Width / (double)width, place.Height / (double)height);
            long w = (long)Math.Round(width * scale), h = (long)Math.Round(height * scale);
            spPr.Add(SlideShapeCollection.Xfrm(place with { X = place.X + ((place.Width - w) / 2), Y = place.Y + ((place.Height - h) / 2), Width = w, Height = h }));
        }

        blipFill.Add(new XElement(PptxNames.A + "stretch", new XElement(PptxNames.A + "fillRect")));
        XElement nonVisual = NonVisual(placeholder, "nvPicPr", "cNvPicPr", ph);
        nonVisual.Element(PptxNames.P + "cNvPicPr")!.Add(new XElement(PptxNames.A + "picLocks", new XAttribute("noGrp", "1"), new XAttribute("noChangeAspect", "1")));
        return (PictureShape)Shapes.Replace(placeholder, new XElement(PptxNames.P + "pic", nonVisual, blipFill, spPr));
    }

    /// <summary>
    /// Puts a table of <paramref name="rows"/> by <paramref name="columns"/> empty cells in <paramref name="placeholder"/>'s
    /// place, filling its box, in PowerPoint's default table style, as PowerPoint does when you insert one into it.
    /// </summary>
    /// <exception cref="ArgumentNullException">The placeholder is null.</exception>
    /// <exception cref="ArgumentException">The shape is not one of this slide's placeholders.</exception>
    /// <exception cref="ArgumentOutOfRangeException">There are fewer than one row or column.</exception>
    /// <exception cref="InvalidOperationException">No one in the placeholder's chain gives it a position.</exception>
    public GraphicFrame FillPlaceholder(SlideShape placeholder, int rows, int columns)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(columns, 1);
        XElement ph = Own(placeholder);
        ShapeTransform box = Box(placeholder);
        XElement nonVisual = NonVisual(placeholder, "nvGraphicFramePr", "cNvGraphicFramePr", ph);
        nonVisual.Element(PptxNames.P + "cNvGraphicFramePr")!.Add(new XElement(PptxNames.A + "graphicFrameLocks", new XAttribute("noGrp", "1")));
        return (GraphicFrame)Shapes.Replace(placeholder, new XElement(PptxNames.P + "graphicFrame",
            nonVisual,
            SlideShapeCollection.Xfrm(box, PptxNames.P + "xfrm"),
            new XElement(PptxNames.A + "graphic", new XElement(PptxNames.A + "graphicData", new XAttribute("uri", PptxNames.TableUri),
                SlideTable.NewElement(rows, columns, box.Width, box.Height)))));
    }

    /// <summary>
    /// Puts a copy of <paramref name="chart"/> in <paramref name="placeholder"/>'s place, filling its box, its values written
    /// into a workbook of its own on save, as <see cref="SlideShapeCollection.AddChart"/> does.
    /// </summary>
    /// <exception cref="ArgumentNullException">The placeholder or the chart is null.</exception>
    /// <exception cref="ArgumentException">The shape is not one of this slide's placeholders, or the chart is one of the newer types.</exception>
    /// <exception cref="InvalidOperationException">No one in the placeholder's chain gives it a position.</exception>
    public GraphicFrame FillPlaceholder(SlideShape placeholder, Chart chart)
    {
        ArgumentNullException.ThrowIfNull(chart);
        XElement ph = Own(placeholder);
        ShapeTransform box = Box(placeholder);
        XElement frame = Shapes.ChartFrame(chart, placeholder.Id, placeholder.Name, SlideShapeCollection.Xfrm(box, PptxNames.P + "xfrm"), new XElement(ph), out Chart copy);
        GraphicFrame made = (GraphicFrame)Shapes.Replace(placeholder, frame);
        made.UseChart(copy);
        return made;
    }

    private static bool Matches(PlaceholderType have, PlaceholderType want) => have == want || (have, want) switch
    {
        (PlaceholderType.CenteredTitle, PlaceholderType.Title) or (PlaceholderType.Title, PlaceholderType.CenteredTitle) => true,
        (PlaceholderType.Content, PlaceholderType.Body) or (PlaceholderType.Body, PlaceholderType.Content) => true,
        _ => false,
    };

    /// <summary>The placeholder's <c>p:ph</c>, checked to be on this slide.</summary>
    private XElement Own(SlideShape placeholder)
    {
        ArgumentNullException.ThrowIfNull(placeholder);
        if (placeholder.Owner != this || placeholder.Group is not null || placeholder.PlaceholderElement is not { } ph || !Shapes.Contains(placeholder))
        {
            throw new ArgumentException("The shape is not one of this slide's placeholders.", nameof(placeholder));
        }

        return ph;
    }

    private static ShapeTransform Box(SlideShape placeholder) => placeholder.EffectiveTransform
        ?? throw new InvalidOperationException("The placeholder has no position, neither its own nor its layout's.");

    /// <summary>The non-visual properties of what takes a placeholder's place: its id, name and description, and its <c>p:ph</c>.</summary>
    private static XElement NonVisual(SlideShape placeholder, string name, string drawing, XElement ph)
    {
        XElement properties = new(PptxNames.P + "cNvPr", new XAttribute("id", PptxNames.Text(placeholder.Id)), new XAttribute("name", placeholder.Name));
        if (placeholder.Description.Length > 0)
        {
            properties.SetAttributeValue("descr", placeholder.Description);
        }

        return new XElement(PptxNames.P + name, properties, new XElement(PptxNames.P + drawing), new XElement(PptxNames.P + "nvPr", new XElement(ph)));
    }
}

/// <summary>Replacing a shape with another.</summary>
public sealed partial class SlideShapeCollection
{
    internal bool Contains(SlideShape shape) => shapes.Contains(shape);

    /// <summary>Puts <paramref name="element"/> where <paramref name="old"/> was, in the tree and in this collection.</summary>
    internal SlideShape Replace(SlideShape old, XElement element)
    {
        int index = shapes.IndexOf(old);
        old.Element.ReplaceWith(element);
        owner.Xml.MarkChanged();
        shapes.RemoveAt(index);
        int count = shapes.Count;
        Add(owner, element, group);
        SlideShape made = shapes[count];
        shapes.RemoveAt(count);
        shapes.Insert(index, made);
        return made;
    }
}
