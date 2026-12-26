using System.Xml.Linq;

using Egap.Documents.Docx;
using Egap.Presentations.Pptx;

namespace Egap.Presentations;

/// <summary>What happens to the shapes when <see cref="Presentation.SetSlideSize(SlideSize, SlideScaling)"/> changes the slide size.</summary>
public enum SlideScaling
{
    /// <summary>Nothing moves: shapes keep their positions and sizes, as setting <see cref="Presentation.SlideSize"/> does.</summary>
    None,

    /// <summary>
    /// PowerPoint's Ensure Fit: each slide's content is scaled by the smaller of the two ratios, text with it, and centred, so
    /// all of it stays on the slide; layouts and masters are stretched to the new size, their text scaled by the smaller ratio.
    /// Making only one side longer scales nothing and centres the slides' content.
    /// </summary>
    Fit,

    /// <summary>
    /// PowerPoint's Maximize: as <see cref="Fit"/>, but by the larger of the two ratios, so the content fills the slide and
    /// may run off two of its edges.
    /// </summary>
    Fill,

    /// <summary>Everything is stretched to the new size, each way by its own ratio; text is scaled by the smaller ratio.</summary>
    Stretch,
}

/// <summary>Changing the slide size with the content scaled to it.</summary>
public sealed partial class Presentation
{
    private const string DiagramDrawingRelationship = "http://schemas.microsoft.com/office/2007/relationships/diagramDrawing";
    private static readonly XName[] FrameNames = [PptxNames.P + "spPr", PptxNames.P + "grpSpPr"];
    private static readonly string[] Insets = ["lIns", "tIns", "rIns", "bIns"];

    /// <summary>
    /// Sets the size of every slide (<see cref="SlideSize"/>) and moves and scales the shapes of every slide, layout and
    /// master as <paramref name="scaling"/> says: their positions and sizes, the sizes of their text, its indents and
    /// spacing, and table rows and columns. Shapes inside groups follow their group.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A side is shorter than 1 inch or longer than 56 inches, or <paramref name="scaling"/> is not a value of the enum.</exception>
    public void SetSlideSize(SlideSize size, SlideScaling scaling)
    {
        if (scaling is < SlideScaling.None or > SlideScaling.Stretch)
        {
            throw new ArgumentOutOfRangeException(nameof(scaling), scaling, "Not a slide scaling.");
        }

        SlideSize old = SlideSize;
        SlideSize = size;
        if (scaling == SlideScaling.None || old == size)
        {
            return;
        }

        double sx = size.Width / (double)old.Width, sy = size.Height / (double)old.Height;
        double small = Math.Min(sx, sy);
        Scale stretch = new(sx, sy, 0, 0, small);
        Scale slides = scaling switch
        {
            SlideScaling.Stretch => stretch,
            _ => Uniform(scaling == SlideScaling.Fit ? small : Math.Max(sx, sy)),
        };

        long[] defaults = DefaultSizes();
        foreach (SlideMaster master in masters)
        {
            Apply(master, stretch, defaults);
            foreach (SlideLayout layout in master.LayoutList)
            {
                Apply(layout, stretch, defaults);
            }
        }

        foreach (Slide slide in Slides)
        {
            Apply(slide, slides, defaults);
        }

        Scale Uniform(double s) => new(s, s, (size.Width - (old.Width * s)) / 2, (size.Height - (old.Height * s)) / 2, s);
    }

    /// <summary>The text sizes of the nine levels of the presentation's default text style, which text boxes take; 18 points where it has none.</summary>
    private long[] DefaultSizes()
    {
        long[] sizes = [.. Enumerable.Repeat(1800L, 9)];
        XElement? style = main.Root.Element(PptxNames.P + "defaultTextStyle");
        for (int level = 1; level <= 9; level++)
        {
            if (PptxNames.Long(style?.Element(PptxNames.A + $"lvl{level}pPr")?.Element(PptxNames.A + "defRPr"), "sz") is long size)
            {
                sizes[level - 1] = size;
            }
        }

        return sizes;
    }

    private static void Apply(SlideBase part, Scale scale, long[] defaults)
    {
        XElement root = part.Xml.Root;
        if (scale.Text != 1)
        {
            // Text boxes take their size from the presentation's default style, which stays: PowerPoint writes the scaled size
            // on each run.
            foreach (XElement shape in root.Descendants(PptxNames.P + "sp").Where(s => s.Element(PptxNames.P + "nvSpPr")?.Element(PptxNames.P + "nvPr")?.Element(PptxNames.P + "ph") is null))
            {
                if (shape.Element(PptxNames.P + "txBody") is { } body)
                {
                    SizeRuns(body, defaults, endMarks: false);
                }
            }

            // A table's cells take the default style too; an empty one's size holds its row's height.
            foreach (XElement body in root.Descendants(PptxNames.A + "tbl").Descendants(PptxNames.A + "txBody"))
            {
                SizeRuns(body, defaults, endMarks: true);
            }
        }

        foreach (OpcRelationship relationship in part.Presentation.Package.Relationships(part.PartName))
        {
            if (!relationship.External && OpcRelationshipTypes.Same(relationship.Type, DiagramDrawingRelationship)
                && part.Presentation.Package.GetPart(relationship.TargetName) is { } drawing)
            {
                ScaleDrawing(part.Presentation.Package.Xml(drawing), scale);
            }
        }

        if (root.Element(PptxNames.P + "cSld")?.Element(PptxNames.P + "spTree") is { } tree)
        {
            foreach (XElement shape in TopShapes(tree))
            {
                if (Frame(shape) is { } frame)
                {
                    Move(frame, scale);
                }

                foreach (XElement table in shape.Descendants(PptxNames.A + "tbl"))
                {
                    ScaleAll(table.Descendants(PptxNames.A + "gridCol"), "w", scale.X);
                    ScaleAll(table.Elements(PptxNames.A + "tr"), "h", scale.Y);
                }
            }
        }

        if (scale.Text != 1)
        {
            foreach (XElement element in root.Descendants())
            {
                if (element.Name.Namespace != PptxNames.A)
                {
                    continue;
                }

                string name = element.Name.LocalName;
                if (name is "rPr" or "defRPr" or "endParaRPr")
                {
                    ScaleSize(element, scale.Text);
                }
                else if (name == "pPr" || (name.Length == 7 && name.StartsWith("lvl", StringComparison.Ordinal) && name.EndsWith("pPr", StringComparison.Ordinal)))
                {
                    ScaleAll([element], "marL", scale.Text);
                    ScaleAll([element], "indent", scale.Text);
                    ScaleAll([element], "defTabSz", scale.Text);
                }
                else if (name == "spcPts")
                {
                    ScaleAll([element], "val", scale.Text);
                }
            }
        }

        part.Xml.MarkChanged();
    }

    /// <summary>Gives each run of a text box without a size its default size: the box's own list style's, or the presentation's.</summary>
    private static void SizeRuns(XElement body, long[] defaults, bool endMarks)
    {
        XElement? list = body.Element(PptxNames.A + "lstStyle");
        foreach (XElement paragraph in body.Elements(PptxNames.A + "p"))
        {
            int level = (int)Math.Clamp(PptxNames.Long(paragraph.Element(PptxNames.A + "pPr"), "lvl") ?? 0, 0, 8);
            long size = PptxNames.Long(list?.Element(PptxNames.A + $"lvl{level + 1}pPr")?.Element(PptxNames.A + "defRPr"), "sz")
                ?? PptxNames.Long(paragraph.Element(PptxNames.A + "pPr")?.Element(PptxNames.A + "defRPr"), "sz") ?? defaults[level];
            bool any = false;
            foreach (XElement run in paragraph.Elements().Where(e => e.Name == PptxNames.A + "r" || e.Name == PptxNames.A + "fld"))
            {
                any = true;
                XElement? properties = run.Element(PptxNames.A + "rPr");
                if (properties is null)
                {
                    properties = new XElement(PptxNames.A + "rPr");
                    run.AddFirst(properties);
                }

                if (properties.Attribute("sz") is null)
                {
                    // Scaled with the other sizes after this.
                    properties.SetAttributeValue("sz", PptxNames.Text(size));
                }
            }

            if (endMarks && !any)
            {
                XElement? end = paragraph.Element(PptxNames.A + "endParaRPr");
                if (end is null)
                {
                    end = new XElement(PptxNames.A + "endParaRPr");
                    paragraph.Add(end);
                }

                if (end.Attribute("sz") is null)
                {
                    end.SetAttributeValue("sz", PptxNames.Text(size));
                }
            }
        }
    }

    /// <summary>
    /// A diagram's drawing (the shapes PowerPoint lays a SmartArt diagram out as) scaled with its frame: positions and sizes
    /// each way, text and insets by the text ratio, text sizes to whole points as PowerPoint lays them out again.
    /// </summary>
    private static void ScaleDrawing(XmlPart drawing, Scale scale)
    {
        foreach (XElement element in drawing.Root.Descendants())
        {
            if (element.Name.LocalName is "xfrm" or "txXfrm" && scale.X != scale.Y && Turned(element))
            {
                Move(element, scale with { Dx = 0, Dy = 0 });
            }

            if (element.Name.Namespace != PptxNames.A)
            {
                continue;
            }

            switch (element.Name.LocalName)
            {
                case "off" or "ext" when scale.X != scale.Y && element.Parent is { Name.LocalName: "xfrm" or "txXfrm" } frame && Turned(frame):
                    break;
                case "off" or "chOff":
                    ScaleAll([element], "x", scale.X);
                    ScaleAll([element], "y", scale.Y);
                    break;
                case "ext" or "chExt":
                    ScaleAll([element], "cx", scale.X);
                    ScaleAll([element], "cy", scale.Y);
                    break;
                case "bodyPr":
                    ScaleInsets(element, scale.Text);
                    break;
                case "rPr" or "defRPr" or "endParaRPr" when PptxNames.Long(element, "sz") is long size:
                    element.SetAttributeValue("sz", PptxNames.Text(Math.Clamp((long)Math.Round(size * scale.Text / 100) * 100, 100, 400_000)));
                    break;
                case "pPr":
                    ScaleAll([element], "marL", scale.Text);
                    ScaleAll([element], "indent", scale.Text);
                    ScaleAll([element], "defTabSz", scale.Text);
                    break;
            }
        }

        drawing.MarkChanged();
    }

    private static void ScaleInsets(XElement body, double factor)
    {
        foreach (string inset in Insets)
        {
            ScaleAll([body], inset, factor);
        }
    }

    /// <summary>The shapes at the top of a tree, those inside a markup-compatibility choice too.</summary>
    private static IEnumerable<XElement> TopShapes(XElement tree)
    {
        foreach (XElement child in tree.Elements())
        {
            if (child.Name.LocalName == "AlternateContent")
            {
                foreach (XElement branch in child.Elements())
                {
                    foreach (XElement shape in branch.Elements())
                    {
                        yield return shape;
                    }
                }
            }
            else if (child.Name.LocalName is not ("nvGrpSpPr" or "grpSpPr" or "extLst"))
            {
                yield return child;
            }
        }
    }

    /// <summary>The shape's own transform: in its shape properties, or a graphic frame's or content part's own.</summary>
    private static XElement? Frame(XElement shape)
    {
        foreach (XName name in FrameNames)
        {
            if (shape.Element(name)?.Element(PptxNames.A + "xfrm") is { } xfrm)
            {
                return xfrm;
            }
        }

        return shape.Elements().FirstOrDefault(e => e.Name.LocalName == "xfrm");
    }

    /// <summary>Whether a transform turns its box nearer to a quarter turn than to upright or upside down.</summary>
    private static bool Turned(XElement frame)
    {
        const long HalfTurn = 10_800_000;
        long turn = (((PptxNames.Long(frame, "rot") ?? 0) % HalfTurn) + HalfTurn) % HalfTurn;
        return turn > HalfTurn / 4 && turn < HalfTurn * 3 / 4;
    }

    private static void Move(XElement frame, Scale scale)
    {
        // The offset and size are of the box before it is turned: a turned box's width runs down the slide and its height
        // across it, about a centre that moves as the slide does.
        if (scale.X != scale.Y && Turned(frame) && frame.Element(PptxNames.A + "off") is { } from && frame.Element(PptxNames.A + "ext") is { } size
            && PptxNames.Long(size, "cx") is long cx && PptxNames.Long(size, "cy") is long cy)
        {
            double x = (((PptxNames.Long(from, "x") ?? 0) + (cx / 2.0)) * scale.X) + scale.Dx;
            double y = (((PptxNames.Long(from, "y") ?? 0) + (cy / 2.0)) * scale.Y) + scale.Dy;
            double width = cx * scale.Y, height = cy * scale.X;
            Set(from, "x", x - (width / 2));
            Set(from, "y", y - (height / 2));
            Set(size, "cx", width);
            Set(size, "cy", height);
            return;
        }

        if (frame.Element(PptxNames.A + "off") is { } offset)
        {
            Set(offset, "x", (PptxNames.Long(offset, "x") ?? 0) * scale.X + scale.Dx);
            Set(offset, "y", (PptxNames.Long(offset, "y") ?? 0) * scale.Y + scale.Dy);
        }

        if (frame.Element(PptxNames.A + "ext") is { } extent)
        {
            ScaleAll([extent], "cx", scale.X);
            ScaleAll([extent], "cy", scale.Y);
        }
    }

    private static void ScaleSize(XElement properties, double factor)
    {
        if (PptxNames.Long(properties, "sz") is long size)
        {
            properties.SetAttributeValue("sz", PptxNames.Text(Math.Clamp((long)Math.Round(size * factor), 100, 400_000)));
        }
    }

    private static void ScaleAll(IEnumerable<XElement> elements, string attribute, double factor)
    {
        foreach (XElement element in elements)
        {
            if (PptxNames.Long(element, attribute) is long value)
            {
                Set(element, attribute, value * factor);
            }
        }
    }

    private static void Set(XElement element, string attribute, double value) => element.SetAttributeValue(attribute, PptxNames.Text((long)Math.Round(value)));

    /// <summary>A change of size: each way's ratio, the shift after it, and the ratio for text.</summary>
    private readonly record struct Scale(double X, double Y, double Dx, double Dy, double Text);
}
