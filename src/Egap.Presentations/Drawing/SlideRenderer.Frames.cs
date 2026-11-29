using System.Numerics;
using System.Xml.Linq;

using Egami.Drawing;

using Egap.Documents;
using Egap.Documents.Charts;
using Egap.Documents.DrawingML;
using Egap.Presentations.Pptx;

namespace Egap.Presentations.Drawing;

/// <summary>Graphic frames that hold a chart, a SmartArt diagram or an embedded object.</summary>
internal sealed partial class SlideRenderer
{
    /// <summary>Draws a chart frame's chart (<c>c:chart</c> or <c>cx:chart</c>) through Egap.Documents' chart renderer, with the page's theme.</summary>
    private void DrawChart(GraphicFrame frame, RectF rect)
    {
        XElement? reference = frame.Element.Element(A + "graphic")?.Element(A + "graphicData")?.Elements().FirstOrDefault(e => e.Name.LocalName == "chart");
        if ((string?)reference?.Attribute(PptxNames.R + "id") is not { } id
            || presentation.Package.Target(frame.Owner.PartName, id) is not { } part
            || presentation.RenderCache.Chart(part) is not { } chart)
        {
            return;
        }

        chart.Draw(canvas, rect, new ChartDrawOptions { Theme = Theme, Provider = Fonts.Provider });
    }

    private static readonly XNamespace Dgm = "http://schemas.openxmlformats.org/drawingml/2006/diagram";
    private static readonly XNamespace Dsp = "http://schemas.microsoft.com/office/drawing/2008/diagram";
    private const string DiagramDrawingRelationship = "http://schemas.microsoft.com/office/2007/relationships/diagramDrawing";

    /// <summary>
    /// Draws a SmartArt diagram from the drawing PowerPoint stores beside its data (<c>dsp:drawing</c>): each shape in its
    /// place in the frame, its text set by the slide text engine. A diagram stored without a drawing stays empty.
    /// </summary>
    private void DrawDiagram(GraphicFrame frame, RectF rect, (double Width, double Height) extent)
    {
        string owner = frame.Owner.PartName;
        XElement? relIds = frame.Element.Element(A + "graphic")?.Element(A + "graphicData")?.Element(Dgm + "relIds");
        if ((string?)relIds?.Attribute(PptxNames.R + "dm") is not { } dm || presentation.Package.Target(owner, dm) is not { } data)
        {
            return;
        }

        PackagePart? drawingPart = null;
        try
        {
            if (presentation.Package.Xml(data).Root.Descendants(Dsp + "dataModelExt").FirstOrDefault() is { } extension
                && (string?)extension.Attribute("relId") is { Length: > 0 } relId)
            {
                drawingPart = presentation.Package.Target(owner, relId);
            }

            drawingPart ??= presentation.Package.Related(data.Name, DiagramDrawingRelationship);
            if (drawingPart is null || presentation.Package.Xml(drawingPart).Root is not { } root || root.Name != Dsp + "drawing" || root.Element(Dsp + "spTree") is not { } tree)
            {
                return;
            }

            ShapePaintContext context = Context(drawingPart.Name);
            DrawDiagramGroup(tree, rect, (0, 0, extent.Width, extent.Height), context);
        }
        catch (DocumentException)
        {
            // A damaged diagram part leaves the frame empty.
        }
    }

    /// <summary>Draws a diagram group's shapes, mapping <paramref name="space"/> (EMUs) onto <paramref name="box"/>.</summary>
    private void DrawDiagramGroup(XElement group, RectF box, (double X, double Y, double Width, double Height) space, ShapePaintContext context)
    {
        if (space.Width <= 0 || space.Height <= 0)
        {
            return;
        }

        double sx = box.Width / space.Width, sy = box.Height / space.Height;
        RectF Map((double X, double Y, double Width, double Height) place) =>
            new((float)(box.X + ((place.X - space.X) * sx)), (float)(box.Y + ((place.Y - space.Y) * sy)), (float)(place.Width * sx), (float)(place.Height * sy));

        foreach (XElement element in group.Elements())
        {
            string name = element.Name.LocalName;
            XElement? spPr = element.Element(Dsp + (name == "grpSp" ? "grpSpPr" : "spPr"));
            XElement? xfrm = spPr?.Element(A + "xfrm");
            if (name is not ("sp" or "grpSp" or "cxnSp" or "pic") || Offset(xfrm, "off", "ext") is not { } place)
            {
                continue;
            }

            RectF rect = Map(place);
            if (name == "grpSp")
            {
                (double X, double Y, double Width, double Height) child = Offset(xfrm, "chOff", "chExt") is { Width: > 0, Height: > 0 } given ? given : place;
                int saved = canvas.Save();
                try
                {
                    ShapePainter.Transform(canvas, rect, xfrm);
                    DrawDiagramGroup(element, rect, child, context);
                }
                finally
                {
                    canvas.RestoreToCount(saved);
                }

                continue;
            }

            XElement? style = element.Element(Dsp + "style");
            ShapePainter.Draw(canvas, rect, spPr, style, context);
            if (element.Element(Dsp + "txBody") is not { } txBody || !txBody.Elements(A + "p").Any())
            {
                continue;
            }

            // The text sits in its own box (dsp:txXfrm), turned by that box's own rotation; without one, in the shape's.
            XElement? txXfrm = element.Element(Dsp + "txXfrm");
            RectF textRect = Offset(txXfrm, "off", "ext") is { } textPlace ? Map(textPlace) : rect;
            double rotation = (PptxNames.Long(txXfrm ?? xfrm, "rot") ?? 0) / 60000.0;
            XElement? runDefaults = TextFrame.FontReference(style?.Element(A + "fontRef"));
            TextFrame frame = new(txBody, new XElement(A + "bodyPr"), runDefaults, null, presentation.Main.Root.Element(P + "defaultTextStyle"), Theme, Fonts, Fields);
            TextEngine.Draw(canvas, textRect, rotation, frame);
        }
    }

    /// <summary>Draws ink (<c>p:contentPart</c>): its InkML part's strokes, fitted to its frame.</summary>
    private void DrawInk(InkShape ink, Func<double, double, double, double, RectF> place)
    {
        if (ink.Transform is not { } box || ink.PartId is not { } id || presentation.Package.Target(ink.Owner.PartName, id) is not { } part)
        {
            return;
        }

        XElement root;
        try
        {
            root = presentation.Package.Xml(part).Root;
        }
        catch (DocumentException)
        {
            return;
        }

        if (root.Name.LocalName == "ink")
        {
            Ink.Draw(canvas, root, place(box.X, box.Y, box.Width, box.Height));
        }
    }
}
