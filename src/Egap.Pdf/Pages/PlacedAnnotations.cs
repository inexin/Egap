using Egap.Pdf.Writing;

namespace Egap.Pdf.Pages;

/// <summary>Copies the widgets and links of pages drawn on other pages onto those pages, moved by each placement.</summary>
internal static class PlacedAnnotations
{
    public static PdfPlacedAnnotationsResult Add(PdfDocument target, List<PdfPagePlacement> placements)
    {
        int widgets = 0, links = 0;
        List<PdfFieldRename> renames = [];
        foreach (IGrouping<PdfDocument, PdfPagePlacement> group in placements.GroupBy<PdfPagePlacement, PdfDocument>(p => p.Source.Document, ReferenceEqualityComparer.Instance))
        {
            PdfDocument source = group.Key;
            ObjectCopier copier = target.CopierFor(source);

            // References to a placed page lead to where it is placed first; to other pages, nowhere.
            foreach (PdfPagePlacement placement in group)
            {
                if (placement.Source.Reference is PdfReference from)
                {
                    copier.MapPage(from, placement.Target.Reference!);
                }
            }

            HashSet<PdfDictionary> claimed = new(ReferenceEqualityComparer.Instance);
            List<PdfAnnotation> added = [];
            foreach (PdfPagePlacement placement in group)
            {
                foreach (PdfAnnotation annotation in placement.Source.Annotations)
                {
                    if (annotation is PdfWidgetAnnotation && placement.FormFields && annotation.Reference is PdfReference reference
                        && claimed.Add(annotation.Dictionary) && copier.Copy(reference) is PdfReference copied
                        && target.Objects[copied] is PdfDictionary widget)
                    {
                        Place(widget, placement);
                        Attach(placement.Target, copied);
                        added.Add(PdfAnnotation.FromDictionary(widget, copied, target));
                        widgets++;
                    }
                    else if (annotation is PdfLinkAnnotation && placement.Links && Link(source, copier, annotation.Dictionary, placement, group) is PdfDictionary link)
                    {
                        Attach(placement.Target, target.Objects.Add(link));
                        links++;
                    }
                }
            }

            if (added.Count > 0)
            {
                ImportExtras.Fields(target, copier, added, PdfImportOptions.Default, renames);
            }
        }

        return new PdfPlacedAnnotationsResult(widgets, links, renames);
    }

    /// <summary>A copy of a link for one placement, its destination moved to where the page it leads to is placed; null when that page is not placed.</summary>
    private static PdfDictionary? Link(PdfDocument source, ObjectCopier copier, PdfDictionary original, PdfPagePlacement placement, IEnumerable<PdfPagePlacement> placements)
    {
        PdfDictionary link = original.Clone();
        link.Remove("P");
        link.Remove("Popup");
        link.Remove("StructParent");
        if (link.Get("Dest") is PdfObject dest)
        {
            if (Destination(source, dest, placements) is not PdfArray moved)
            {
                return null;
            }

            link["Dest"] = moved;
        }
        else if (link.Get<PdfDictionary>("A") is PdfDictionary action && action.GetName("S")?.Value == "GoTo")
        {
            if (Destination(source, action["D"], placements) is not PdfArray moved)
            {
                return null;
            }

            PdfDictionary goTo = action.Clone();
            goTo["D"] = moved;
            goTo.Remove("Next");
            link["A"] = goTo;
        }

        PdfDictionary copy = (PdfDictionary)copier.Copy(link);
        Place(copy, placement);
        if (copy.Get<PdfArray>("QuadPoints") is PdfArray quads)
        {
            PdfArray movedQuads = [];
            for (int i = 0; i + 1 < quads.Count; i += 2)
            {
                PdfPoint point = placement.Matrix.Transform(new PdfPoint(quads.GetNumber(i) ?? 0, quads.GetNumber(i + 1) ?? 0));
                movedQuads.Add(new PdfReal(point.X));
                movedQuads.Add(new PdfReal(point.Y));
            }

            copy["QuadPoints"] = movedQuads;
        }

        return copy;
    }

    /// <summary>
    /// A destination in the source moved to the target page where its page is placed first, as an array whose page is the
    /// source page's reference (the copier maps it); null when it names no page that is placed.
    /// </summary>
    private static PdfArray? Destination(PdfDocument source, PdfObject? value, IEnumerable<PdfPagePlacement> placements)
    {
        if (source.NamedDestinations.Resolve(value) is not PdfDestination destination || destination.PageReference is not PdfReference page
            || placements.FirstOrDefault(p => p.Source.Reference is PdfReference r && r.Equals(page)) is not PdfPagePlacement placed)
        {
            return null;
        }

        PdfMatrix m = placed.Matrix;
        PdfPoint? Move(double? x, double? y) => x is null && y is null ? null : m.Transform(new PdfPoint(x ?? 0, y ?? 0));
        PdfPoint? topLeft = Move(destination.Left, destination.Top);
        PdfPoint? bottomRight = Move(destination.Right, destination.Bottom);
        PdfDestination moved = destination with
        {
            Left = destination.Left is null ? null : topLeft?.X,
            Top = destination.Top is null ? null : topLeft?.Y,
            Right = destination.Right is null ? null : bottomRight?.X,
            Bottom = destination.Bottom is null ? null : bottomRight?.Y,
        };
        return moved.ToArray();
    }

    /// <summary>The annotation's rectangle moved by the placement, and its page set to the target.</summary>
    private static void Place(PdfDictionary annotation, PdfPagePlacement placement)
    {
        annotation["P"] = placement.Target.Reference!;
        if (PdfRectangle.FromArray(annotation.Get<PdfArray>("Rect")) is PdfRectangle rectangle)
        {
            annotation["Rect"] = placement.Matrix.Transform(rectangle.Normalize()).Normalize().ToArray();
        }
    }

    private static void Attach(PdfPage page, PdfReference annotation)
    {
        if (page.Dictionary.Get<PdfArray>("Annots") is PdfArray annots)
        {
            annots.Add(annotation);
        }
        else
        {
            page.Dictionary["Annots"] = new PdfArray([annotation]);
        }
    }
}
