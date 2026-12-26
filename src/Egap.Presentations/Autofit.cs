using System.Xml.Linq;

using Egap.Presentations.Drawing;
using Egap.Presentations.Pptx;

namespace Egap.Presentations;

/// <summary>What a shape does when its text does not fit it (<c>a:bodyPr</c>'s autofit), as PowerPoint's Autofit options.</summary>
public enum TextAutofit
{
    /// <summary>Nothing: the text runs out of the shape (<c>a:noAutofit</c>, or none set).</summary>
    None,

    /// <summary>The text shrinks on overflow (<c>a:normAutofit</c>): its font scale and line spacing are cut until it fits.</summary>
    ShrinkOnOverflow,

    /// <summary>The shape grows or shrinks to the height of its text (<c>a:spAutoFit</c>).</summary>
    ResizeShape,
}

/// <summary>A text body's autofit.</summary>
public sealed partial class TextBody
{
    private static readonly string[] AutofitNames = ["noAutofit", "normAutofit", "spAutoFit"];

    /// <summary>
    /// What the shape does when its text does not fit: its own setting, or else its placeholder's on the layout or master.
    /// Setting it writes the shape's own, and fits the text at once.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value set is not one of the enum's.</exception>
    public TextAutofit Autofit
    {
        get
        {
            foreach (XElement body in Chain())
            {
                if (AutofitOf(body.Element(PptxNames.A + "bodyPr")) is { } own)
                {
                    return own.Name.LocalName switch
                    {
                        "normAutofit" => TextAutofit.ShrinkOnOverflow,
                        "spAutoFit" => TextAutofit.ResizeShape,
                        _ => TextAutofit.None,
                    };
                }
            }

            return TextAutofit.None;
        }

        set
        {
            if (value is < TextAutofit.None or > TextAutofit.ResizeShape)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "Not a text autofit.");
            }

            SetAutofit(new XElement(PptxNames.A + AutofitNames[(int)value]));
            Fit();
        }
    }

    /// <summary>
    /// The font scale the shape's shrinking text is drawn at, from 0.25 to 1 (<c>a:normAutofit/@fontScale</c>): 1 when the
    /// text is not shrunk.
    /// </summary>
    public double FontScale => (PptxNames.Percent(OwnAutofit(), "fontScale") ?? 100_000) / 100_000.0;

    /// <summary>How much the shape's shrinking text's line spacing is cut, from 0 to 0.2 (<c>a:normAutofit/@lnSpcReduction</c>).</summary>
    public double LineSpacingReduction => (PptxNames.Percent(OwnAutofit(), "lnSpcReduction") ?? 0) / 100_000.0;

    /// <summary>
    /// Fits the text to its shape as <see cref="Autofit"/> says, as PowerPoint does when the text changes: text that shrinks
    /// on overflow gets the font scale and line spacing cut that make it fit, measured as it is drawn; a shape that resizes
    /// to its text gets its height. A shape whose text runs down the box, or that has no position, is left as it is; so is
    /// a table cell's text, whose row grows instead. Text changed through the model is fitted on save on its own.
    /// </summary>
    public void Fit()
    {
        if (Shape is not AutoShape shape || Element.Parent is null)
        {
            return;
        }

        switch (Autofit)
        {
            case TextAutofit.ShrinkOnOverflow:
                if (SlideRenderer.Shrink(shape) is (int scale, int cut))
                {
                    XElement fit = new(PptxNames.A + "normAutofit");
                    fit.SetAttributeValue("fontScale", scale == 100_000 ? null : PptxNames.Text(scale));
                    fit.SetAttributeValue("lnSpcReduction", cut == 0 ? null : PptxNames.Text(cut));
                    SetAutofit(fit);
                }

                break;
            case TextAutofit.ResizeShape:
                if (SlideRenderer.FittedHeight(shape) is long height && shape.EffectiveTransform is { } place && place.Height != height)
                {
                    shape.Transform = place with { Height = height };
                }

                break;
        }

        Shape.Owner.Presentation.TextFitted(this);
    }

    private XElement? OwnAutofit() => AutofitOf(Element.Element(PptxNames.A + "bodyPr"));

    private static XElement? AutofitOf(XElement? bodyPr) =>
        bodyPr?.Elements().FirstOrDefault(e => e.Name.Namespace == PptxNames.A && AutofitNames.Contains(e.Name.LocalName));

    /// <summary>The shape's text body, then its placeholder's on the layout and master.</summary>
    private IEnumerable<XElement> Chain()
    {
        yield return Element;
        SlideShape? current = Shape is AutoShape ? Shape.InheritedPlaceholder : null;
        for (int depth = 0; current is not null && depth < 3; depth++)
        {
            if (current.Element.Element(PptxNames.P + "txBody") is { } body)
            {
                yield return body;
            }

            current = current.InheritedPlaceholder;
        }
    }

    /// <summary>Writes the body's own autofit element in its place in <c>a:bodyPr</c>, after any warp.</summary>
    private void SetAutofit(XElement fit)
    {
        XElement bodyPr = Element.Element(PptxNames.A + "bodyPr") ?? AddBodyProperties();
        XElement? old = AutofitOf(bodyPr);
        if (old is not null && XNode.DeepEquals(old, fit))
        {
            return;
        }

        old?.Remove();
        if (bodyPr.Element(PptxNames.A + "prstTxWarp") is { } warp)
        {
            warp.AddAfterSelf(fit);
        }
        else
        {
            bodyPr.AddFirst(fit);
        }

        Shape.Changed();

        XElement AddBodyProperties()
        {
            XElement made = new(PptxNames.A + "bodyPr");
            Element.AddFirst(made);
            return made;
        }
    }
}

/// <summary>Fitting text to shapes.</summary>
public abstract partial class SlideBase
{
    /// <summary>Fits the text of every shape here, in groups too, as <see cref="TextBody.Fit"/> does.</summary>
    public void FitText()
    {
        Fit(Shapes);

        static void Fit(SlideShapeCollection shapes)
        {
            foreach (SlideShape shape in shapes)
            {
                if (shape is AutoShape { TextBody: { } body })
                {
                    body.Fit();
                }
                else if (shape is GroupShape group)
                {
                    Fit(group.Shapes);
                }
            }
        }
    }
}

/// <summary>Fitting text to shapes.</summary>
public sealed partial class Presentation
{
    private readonly HashSet<TextBody> editedText = [];

    /// <summary>Fits the text of every shape on every slide, as <see cref="TextBody.Fit"/> does.</summary>
    public void FitText()
    {
        foreach (Slide slide in Slides)
        {
            slide.FitText();
        }
    }

    /// <summary>Notes that a text body's text changed, so that a save fits it.</summary>
    internal void TextEdited(TextBody body) => editedText.Add(body);

    internal void TextFitted(TextBody body) => editedText.Remove(body);

    /// <summary>Brings what the model holds apart from the XML into it before a save: edited text fitted, edited charts written.</summary>
    private void PrepareSave()
    {
        FitEditedText();
        WriteCharts();
    }

    /// <summary>Fits the text changed through the model since it was last fitted, before a save.</summary>
    private void FitEditedText()
    {
        foreach (TextBody body in editedText.ToList())
        {
            if (body.Element.Document is not null && body.Shape.Owner.Xml.Document == body.Element.Document)
            {
                body.Fit();
            }
        }

        editedText.Clear();
    }
}
