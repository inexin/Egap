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

            // A widget an earlier call or import put on a page is left there: a page's fields come along once.
            HashSet<PdfReference>? attached = null;
            foreach (PdfPagePlacement placement in group)
            {
                foreach (PdfAnnotation annotation in placement.Source.Annotations)
                {
                    if (annotation is PdfWidgetAnnotation && placement.FormFields && annotation.Reference is PdfReference reference
                        && claimed.Add(annotation.Dictionary) && copier.Copy(reference) is PdfReference copied
                        && target.Objects[copied] is PdfDictionary widget && (attached ??= Attached(target)).Add(copied))
                    {
                        Place(widget, placement);
                        Turn(target, copier, annotation.Dictionary, widget, placement.Matrix);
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
        // A destination is set after copying: its page is the target's, not one of the source's to be copied.
        PdfArray? direct = null, gone = null;
        if (link.Get("Dest") is PdfObject dest)
        {
            if ((direct = Destination(source, dest, placements)) is null)
            {
                return null;
            }

            link.Remove("Dest");
        }
        else if (link.Get<PdfDictionary>("A") is PdfDictionary action && action.GetName("S")?.Value == "GoTo")
        {
            if ((gone = Destination(source, action["D"], placements)) is null)
            {
                return null;
            }

            PdfDictionary goTo = action.Clone();
            goTo.Remove("D");
            goTo.Remove("Next");
            link["A"] = goTo;
        }

        PdfDictionary copy = (PdfDictionary)copier.Copy(link);
        if (direct is not null)
        {
            copy["Dest"] = direct;
        }

        if (gone is not null)
        {
            copy.Get<PdfDictionary>("A")!["D"] = gone;
        }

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
    /// A destination in the source moved to the target page where its page is placed first; null when it names no page that
    /// is placed.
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
        PdfArray array = moved.ToArray();
        array[0] = placed.Target.Reference!;
        return array;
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

    /// <summary>The annotations already on the document's pages.</summary>
    private static HashSet<PdfReference> Attached(PdfDocument target)
    {
        HashSet<PdfReference> attached = [];
        foreach (PdfPage page in target.Pages)
        {
            if (page.Dictionary.Get<PdfArray>("Annots") is PdfArray annots)
            {
                for (int i = 0; i < annots.Count; i++)
                {
                    if (annots[i] is PdfReference reference)
                    {
                        attached.Add(reference);
                    }
                }
            }
        }

        return attached;
    }

    /// <summary>
    /// A widget placed turned by quarters turns with its page: its appearance streams get the turn in their /Matrix, in copies
    /// of their own, and /MK /R says how it now stands, for when it is drawn again.
    /// </summary>
    private static void Turn(PdfDocument target, ObjectCopier copier, PdfDictionary original, PdfDictionary widget, PdfMatrix placement)
    {
        double scale = Math.Max(Math.Abs(placement.A), Math.Max(Math.Abs(placement.B), Math.Max(Math.Abs(placement.C), Math.Abs(placement.D))));
        bool Zero(double value) => Math.Abs(value) <= scale * 1e-6;
        (int Degrees, PdfMatrix By)? turn = placement switch
        {
            _ when Zero(placement.B) && Zero(placement.C) && placement.A > 0 && placement.D > 0 => (0, PdfMatrix.Identity),
            _ when Zero(placement.B) && Zero(placement.C) && placement.A < 0 && placement.D < 0 => (180, new PdfMatrix(-1, 0, 0, -1, 0, 0)),
            _ when Zero(placement.A) && Zero(placement.D) && placement.B > 0 && placement.C < 0 => (90, new PdfMatrix(0, 1, -1, 0, 0, 0)),
            _ when Zero(placement.A) && Zero(placement.D) && placement.B < 0 && placement.C > 0 => (270, new PdfMatrix(0, -1, 1, 0, 0, 0)),
            _ => null,
        };
        if (turn is not (int degrees, PdfMatrix by))
        {
            target.Log.Add(PdfWarningCode.AppearanceNotDrawn, "A field placed skewed, mirrored or turned by other than quarters keeps the appearance it had.");
            return;
        }

        if (degrees == 0)
        {
            return;
        }

        PdfDictionary marks = widget.Get<PdfDictionary>("MK")?.Clone() ?? [];
        long rotation = (((original.Get<PdfDictionary>("MK")?.GetInt("R") ?? 0) + degrees) % 360 + 360) % 360;
        marks["R"] = new PdfInteger(rotation);
        widget["MK"] = marks;
        if (original.Get<PdfDictionary>("AP") is not PdfDictionary appearances)
        {
            return;
        }

        PdfObject? Turned(PdfObject value)
        {
            if (value.Resolve() is not PdfStream stream || copier.Copy(value) is not PdfObject brought || brought.Resolve() is not PdfStream copied)
            {
                return null;
            }

            PdfMatrix own = stream.Dictionary.Get<PdfArray>("Matrix") is { Count: 6 } m
                ? new(m.GetNumber(0) ?? 1, m.GetNumber(1) ?? 0, m.GetNumber(2) ?? 0, m.GetNumber(3) ?? 1, m.GetNumber(4) ?? 0, m.GetNumber(5) ?? 0)
                : PdfMatrix.Identity;
            PdfMatrix matrix = own * by;
            PdfStream turned = new(copied.Dictionary.Clone(), copied.Data) { Origin = copied.Origin };
            turned.Dictionary["Matrix"] = new PdfArray([new PdfReal(matrix.A), new PdfReal(matrix.B), new PdfReal(matrix.C), new PdfReal(matrix.D), new PdfReal(matrix.E), new PdfReal(matrix.F)]);
            return target.Objects.Add(turned);
        }

        PdfDictionary made = [];
        foreach ((PdfName kind, PdfObject value) in appearances.Entries)
        {
            if (value.Resolve() is PdfDictionary states)
            {
                PdfDictionary each = [];
                foreach ((PdfName state, PdfObject stream) in states.Entries)
                {
                    if (Turned(stream) is PdfObject turned)
                    {
                        each[state] = turned;
                    }
                }

                made[kind] = each;
            }
            else if (Turned(value) is PdfObject turned)
            {
                made[kind] = turned;
            }
        }

        widget["AP"] = made;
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
