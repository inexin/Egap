using System.Globalization;
using System.Xml.Linq;

using Egap.Documents.Charts;
using Egap.Presentations.Drawing;

using static Egap.Documents.Odf.OdfNames;

namespace Egap.Presentations.Odp;

/// <summary>Charts as ODF chart objects.</summary>
internal sealed partial class OdpWriter
{
    private long chartCells;

    /// <summary>
    /// A chart frame as a draw:frame holding a draw:object: an "Object N" sub-document with the chart and its data (ODF 1.3
    /// Part 3, 10.4.6), and a picture of the chart as Egap draws it in ObjectReplacements for applications that draw no charts.
    /// Null when the frame's chart is one ODF has no form for (the newer chart types, <c>cx:</c>), which is then drawn as a picture.
    /// </summary>
    private XElement? ChartFrame(GraphicFrame frame, Sheet sheet, Placement place, Box own)
    {
        if (frame.ReadChart() is not { } chart || !OdpChartWriter.Writes(chart) || own.Width <= 0 || own.Height <= 0)
        {
            return null;
        }

        double points = ShapeTransform.EmusPerPoint;
        // A chart is written again for each frame that shows it, so the deck's charts share one limit on their data cells.
        OdpChartWriter writer = new(chart, sheet.Theme, own.Width / points, own.Height / points, (deck.Package.Limits.MaxEntries * 200L) - chartCells);
        (XElement content, XElement styles) = writer.Write();
        chartCells += writer.Cells;
        string folder = "Object " + (objects.Count + 1).ToString(CultureInfo.InvariantCulture);
        objects.Add((folder, content, styles));

        Box box = place.Map(own);
        XElement element = new(DrawNs + "frame",
            new XAttribute(DrawNs + "style-name", sheet.Styles.Style("graphic", new XElement(StyleNs + "graphic-properties",
                new XAttribute(DrawNs + "fill", "none"), new XAttribute(DrawNs + "stroke", "none")))),
            new XAttribute(DrawNs + "name", frame.Name),
            new XAttribute(DrawNs + "id", NewId()));
        Position(element, box, box.Rotation);
        element.Add(new XElement(DrawNs + "object",
            new XAttribute(XLinkNs + "href", "./" + folder), new XAttribute(XLinkNs + "type", "simple"), new XAttribute(XLinkNs + "show", "embed"), new XAttribute(XLinkNs + "actuate", "onLoad")));
        if (SlideRenderer.RenderAlone(frame, own.X, own.Y, own.Width, own.Height, 2) is { } png)
        {
            string path = "ObjectReplacements/" + folder;
            files.Add((path, png, "image/png"));
            element.Add(new XElement(DrawNs + "image",
                new XAttribute(XLinkNs + "href", path), new XAttribute(XLinkNs + "type", "simple"), new XAttribute(XLinkNs + "show", "embed"), new XAttribute(XLinkNs + "actuate", "onLoad")));
        }

        element.Add(Titles(frame));
        return element;
    }
}
