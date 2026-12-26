using System.Xml.Linq;

using Egap.Documents;
using Egap.Documents.Docx;
using Egap.Presentations.Pptx;

namespace Egap.Presentations;

/// <summary>Adding, removing and moving slides: the parts, relationships and slide list entries they need.</summary>
public sealed partial class Presentation
{
    /// <summary>The placeholder types a new slide leaves to its layout and master: they show only when the slide turns them on.</summary>
    private static readonly string[] HeaderFooterTypes = ["dt", "ftr", "sldNum", "hdr"];

    internal Slide InsertSlide(int index, SlideLayout layout, bool lastSection = false)
    {
        string name = Package.UniqueName("/ppt/slides/slide", ".xml");
        Package.AddXmlPart(name, DefaultTemplate.Ct + "slide+xml", DefaultTemplate.Slide());
        Package.AddRelationship(name, PptxNames.SlideLayoutRelationship, layout.PartName);
        Slide slide = AddSlideEntry(index, name, layout, lastSection);
        CopyPlaceholders(slide, layout);
        return slide;
    }

    internal void RemoveSlide(Slide slide)
    {
        string? rid = (string?)slide.IdElement.Attribute(PptxNames.R + "id");
        slide.IdElement.Remove();
        if (rid is not null)
        {
            // Custom shows list slides by the same relationship.
            foreach (XElement shown in main.Root.Descendants(PptxNames.P + "sld").Where(e => (string?)e.Attribute(PptxNames.R + "id") == rid).ToList())
            {
                shown.Remove();
            }

            Package.RemoveRelationship(main.Part.Name, rid);
        }

        main.MarkChanged();
        RemoveLinksTo(slide);
        Slides.List.Remove(slide);
        Sections.SlideRemoved(slide);
        List<string> related = [.. Package.Relationships(slide.PartName).Where(r => !r.External).Select(r => r.TargetName)];
        Package.RemovePart(slide.PartName);
        Package.RemoveUnreferenced(related);
    }

    /// <summary>
    /// Takes the click and hover links to a slide about to go out of the other slides, layouts, masters and notes pages, with
    /// their relationships, so that nothing is left pointing at a part that is not there.
    /// </summary>
    private void RemoveLinksTo(Slide slide)
    {
        // The slide's own notes page goes out with it, so it is not read.
        string? notes = Package.Related(slide.PartName, PptxNames.NotesSlideRelationship)?.Name;
        foreach ((string source, string id) in Package.RelationshipsTo(slide.PartName, PptxNames.SlideRelationship))
        {
            // The presentation's own entry is the slide list's, taken out already.
            if (source == main.Part.Name || source == slide.PartName || source == notes || Package.GetPart(source) is not { } part)
            {
                continue;
            }

            XmlPart xml;
            try
            {
                xml = Package.Xml(part);
            }
            catch (DocumentException)
            {
                continue;
            }

            bool removed = RemoveReferences(xml, id);
            bool stillUsed = xml.Root.Descendants().Attributes().Any(a => a.Name.Namespace == PptxNames.R && a.Value == id);

            // A notes page relates to its slide without naming it in its XML; that relationship stays.
            if (!stillUsed && (removed || !part.ContentType.EndsWith(".notesSlide+xml", StringComparison.OrdinalIgnoreCase)))
            {
                Package.RemoveRelationship(source, id);
            }
        }
    }

    internal void MoveSlide(Slide slide, int index)
    {
        Slides.List.Remove(slide);
        slide.IdElement.Remove();
        if (index < Slides.Count)
        {
            Slides[index].IdElement.AddBeforeSelf(slide.IdElement);
        }
        else if (Slides.Count > 0)
        {
            Slides[^1].IdElement.AddAfterSelf(slide.IdElement);
        }
        else
        {
            main.Root.Element(PptxNames.P + "sldIdLst")!.Add(slide.IdElement);
        }

        Slides.List.Insert(index, slide);
        main.MarkChanged();
    }

    /// <summary>
    /// Gives a new slide an empty placeholder for each of its layout's, as PowerPoint does, so that it shows the layout's
    /// prompts; the date, footer, slide number and header stay on the layout.
    /// </summary>
    private static void CopyPlaceholders(Slide slide, SlideLayout layout)
    {
        XElement tree = slide.ShapeTree;
        uint id = 2;
        foreach (SlideShape shape in layout.Shapes)
        {
            XElement? ph = shape.PlaceholderElement;
            if (shape is not AutoShape || ph is null || HeaderFooterTypes.Contains((string?)ph.Attribute("type")))
            {
                continue;
            }

            XElement copy = new(ph.Name, ph.Attributes().Where(a => a.Name.LocalName is "type" or "orient" or "sz" or "idx"));
            tree.Add(new XElement(PptxNames.P + "sp",
                new XElement(PptxNames.P + "nvSpPr",
                    new XElement(PptxNames.P + "cNvPr", new XAttribute("id", PptxNames.Text(id++)), new XAttribute("name", shape.Name)),
                    new XElement(PptxNames.P + "cNvSpPr", new XElement(PptxNames.A + "spLocks", new XAttribute("noGrp", "1"))),
                    new XElement(PptxNames.P + "nvPr", copy)),
                new XElement(PptxNames.P + "spPr"),
                TextBody.NewElement("")));
        }

        slide.Xml.MarkChanged();
    }
}
