using System.Xml.Linq;

using Egap.Documents;
using Egap.Documents.Charts;
using Egap.Documents.Docx;
using Egap.Presentations.Pptx;

namespace Egap.Presentations;

/// <summary>A chart frame's chart.</summary>
public sealed partial class GraphicFrame
{
    private Chart? chart;
    private bool chartRead;

    /// <summary>
    /// The chart the frame holds, as Egap.Documents' chart model reads and changes it: its plots, series, values, axes,
    /// titles and formats. Change it in place; a save writes the chart, and writes its values into the workbook it keeps
    /// them in, so that PowerPoint's Edit Data shows them: series without cells get them, and references are cut or grown
    /// to their values. Null when the frame holds something else, or its chart part is missing or not a chart.
    /// </summary>
    public Chart? Chart
    {
        get
        {
            if (chartRead)
            {
                return chart;
            }

            chartRead = true;
            XElement? reference = Kind == GraphicFrameKind.Chart
                ? Element.Element(PptxNames.A + "graphic")?.Element(PptxNames.A + "graphicData")?.Elements().FirstOrDefault(e => e.Name.LocalName == "chart")
                : null;
            PptxPackage package = Owner.Presentation.Package;
            if ((string?)reference?.Attribute(PptxNames.R + "id") is not { } id || package.Target(Owner.PartName, id) is not { } part)
            {
                return null;
            }

            try
            {
                XmlPart xml = package.Xml(part);
                XElement? style = package.Related(part.Name, "http://schemas.microsoft.com/office/2011/relationships/chartStyle") is { } stylePart ? package.Xml(stylePart).Root : null;
                chart = Chart.Read(xml.Document, style);
            }
            catch (DocumentException)
            {
                chart = null;
            }

            if (chart is not null)
            {
                Owner.Presentation.TrackChart(chart, package.Xml(part), made: false);
            }

            return chart;
        }
    }

    /// <summary>
    /// The frame's chart as its part holds it, read afresh and not tracked for saving: what a writer of another format reads.
    /// Null when the frame holds no chart, or its part is missing or not a chart.
    /// </summary>
    internal Chart? ReadChart()
    {
        XElement? reference = Kind == GraphicFrameKind.Chart
            ? Element.Element(PptxNames.A + "graphic")?.Element(PptxNames.A + "graphicData")?.Elements().FirstOrDefault(e => e.Name.LocalName == "chart")
            : null;
        PptxPackage package = Owner.Presentation.Package;
        if ((string?)reference?.Attribute(PptxNames.R + "id") is not { } id || package.Target(Owner.PartName, id) is not { } part)
        {
            return null;
        }

        try
        {
            XElement? style = package.Related(part.Name, "http://schemas.microsoft.com/office/2011/relationships/chartStyle") is { } stylePart ? package.Xml(stylePart).Root : null;
            return Chart.Read(new XDocument(package.Xml(part).Document), style);
        }
        catch (DocumentException)
        {
            return null;
        }
    }

    internal void UseChart(Chart made)
    {
        chart = made;
        chartRead = true;
    }
}

/// <summary>Adding charts.</summary>
public sealed partial class SlideShapeCollection
{
    private const string ChartRelationship = PptxNames.Office + "chart";

    /// <summary>
    /// Adds a frame holding a copy of <paramref name="chart"/>, made with <see cref="Chart.Create"/> or taken from another
    /// frame, a workbook or a document, with its series' values written into a workbook of its own on save, as PowerPoint
    /// keeps a chart's data. The frame's <see cref="GraphicFrame.Chart"/> is the copy. The pictures and drawings of a chart
    /// taken from another frame of this presentation come with it; those of a chart from anywhere else are left out.
    /// </summary>
    /// <exception cref="ArgumentNullException">The chart is null.</exception>
    /// <exception cref="ArgumentException">The chart is one of the newer types (<c>cx:</c>), which Egap does not add to slides yet.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The width or height is negative.</exception>
    public GraphicFrame AddChart(Chart chart, ShapeTransform transform)
    {
        ArgumentNullException.ThrowIfNull(chart);
        uint id = NewId(transform);
        return (GraphicFrame)Append(ChartFrame(chart, id, "Chart " + PptxNames.Text(id - 1), Xfrm(transform, PptxNames.P + "xfrm"), null, out Chart copy), copy);
    }

    /// <summary>A chart frame's element, its chart's part and relationship made.</summary>
    internal XElement ChartFrame(Chart chart, uint id, string name, XElement? xfrm, XElement? placeholder, out Chart copy)
    {
        if (chart.IsExtended)
        {
            throw new ArgumentException("Charts of the newer types (cx:) cannot be added to slides yet.", nameof(chart));
        }

        copy = chart.Clone();
        PptxPackage package = owner.Presentation.Package;
        string partName = package.UniqueName("/ppt/charts/chart", ".xml");

        // A copy keeps no tie to the workbook it came from: its own is made on save.
        foreach (XElement external in copy.Root.Elements().Where(e => e.Name.LocalName == "externalData").ToList())
        {
            external.Remove();
        }

        string? source = owner.Presentation.PartOfChart(chart);
        package.AddXmlPart(partName, "application/vnd.openxmlformats-officedocument.drawingml.chart+xml", copy.Root.Document!);
        BringRelated(package, copy.Root, source, partName);
        string rid = package.AddRelationship(owner.PartName, ChartRelationship, partName);
        owner.Presentation.TrackChart(copy, package.Xml(package.GetPart(partName)!), made: true);
        XElement nonVisual = NonVisualElement("nvGraphicFramePr", "cNvGraphicFramePr", id, name);
        nonVisual.Element(PptxNames.P + "cNvGraphicFramePr")!.Add(new XElement(PptxNames.A + "graphicFrameLocks", new XAttribute("noGrp", "1")));
        if (placeholder is not null)
        {
            nonVisual.Element(PptxNames.P + "nvPr")!.Add(placeholder);
        }

        XNamespace c = PptxNames.ChartUri;
        return new XElement(PptxNames.P + "graphicFrame",
            nonVisual,
            xfrm,
            new XElement(PptxNames.A + "graphic", new XElement(PptxNames.A + "graphicData", new XAttribute("uri", PptxNames.ChartUri),
                new XElement(c + "chart", new XAttribute(XNamespace.Xmlns + "c", c.NamespaceName), new XAttribute(XNamespace.Xmlns + "r", PptxNames.R.NamespaceName), new XAttribute(PptxNames.R + "id", rid)))));
    }

    /// <summary>
    /// Makes what a copied chart's <c>r:</c> ids name hers too: from the part it was copied from, a picture shared and a
    /// drawing over it copied. An id with nothing to name (a chart from outside this presentation) goes with its element.
    /// </summary>
    private static void BringRelated(PptxPackage package, XElement root, string? source, string partName)
    {
        foreach (XElement element in root.Descendants().Where(e => e.Attributes().Any(Names)).ToList())
        {
            if (element.Document is null)
            {
                continue;
            }

            foreach (XAttribute attribute in element.Attributes().Where(Names).ToList())
            {
                if (source is not null && package.Relationship(source, attribute.Value) is { } relationship
                    && (relationship.External || package.GetPart(relationship.TargetName) is not null))
                {
                    string type = PartCopier.Transitional(relationship.Type);
                    string to = relationship.External ? relationship.Target
                        : OpcRelationshipTypes.Same(type, PptxNames.ImageRelationship) ? relationship.TargetName
                        : new PartCopier(package, package).Copy(relationship.TargetName);
                    if (package.Relationship(partName, attribute.Value) is null)
                    {
                        package.AddRelationship(partName, type, to, attribute.Value, relationship.External);
                    }
                }
                else if (element.Name == PptxNames.A + "blip")
                {
                    // A picture fill without its picture is no fill: the automatic one draws.
                    element.Parent!.Remove();
                    break;
                }
                else
                {
                    element.Remove();
                    break;
                }
            }
        }

        static bool Names(XAttribute attribute) => attribute.Name.Namespace == PptxNames.R && attribute.Value.Length > 0;
    }

    private SlideShape Append(XElement element, Chart chart)
    {
        SlideShape shape = Append(element);
        ((GraphicFrame)shape).UseChart(chart);
        return shape;
    }
}

/// <summary>Charts read and made, written on save.</summary>
public sealed partial class Presentation
{
    private readonly List<(Chart Chart, XmlPart Part, bool Made)> charts = [];

    internal void TrackChart(Chart chart, XmlPart part, bool made)
    {
        if (!charts.Exists(c => c.Chart == chart))
        {
            charts.Add((chart, part, made));
        }
    }

    /// <summary>The name of the part a chart read or made here is kept in, or null for a chart from elsewhere.</summary>
    internal string? PartOfChart(Chart chart)
    {
        foreach ((Chart tracked, XmlPart part, _) in charts)
        {
            if (tracked == chart && Package.GetPart(part.Part.Name) is { } current && current.Xml == part)
            {
                return current.Name;
            }
        }

        return null;
    }

    /// <summary>Writes each chart changed or made since it was read into its part, and its values into its workbook.</summary>
    private void WriteCharts()
    {
        for (int i = 0; i < charts.Count; i++)
        {
            (Chart chart, XmlPart part, bool made) = charts[i];
            if (Package.GetPart(part.Part.Name) is not { } current || current.Xml != part)
            {
                continue;
            }

            if (made || chart.IsChanged)
            {
                part.MarkChanged();
                EmbeddedWorkbook.Sync(Package, chart, part);
                charts[i] = (chart, part, false);
                chart.AcceptChanges();
            }
        }
    }
}
