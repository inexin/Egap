namespace Egap.Pdf.Forms;

/// <summary>
/// The fields of many widgets, for one pass over them such as a render: each field's widgets are listed once, and the form
/// is walked once at most for the widgets no <c>/Parent</c> leads to. It reads the document as it is when first asked, so
/// it does not outlive the pass.
/// </summary>
internal sealed class WidgetFields(PdfDocument document)
{
    private readonly Dictionary<PdfDictionary, PdfField> fields = new(ReferenceEqualityComparer.Instance);
    // Keyed by the field's dictionary, or by a long /Kids array that many fields may share.
    private readonly Dictionary<object, HashSet<PdfDictionary>> shown = new(ReferenceEqualityComparer.Instance);
    private Dictionary<PdfDictionary, PdfField>? owners;

    /// <summary>The view of a field below the fields its <c>/Parent</c> chain names.</summary>
    public PdfField Field(PdfDictionary dictionary, PdfReference? reference)
    {
        if (!fields.TryGetValue(dictionary, out PdfField? field))
        {
            fields[dictionary] = field = PdfField.WithParents(dictionary, reference, document);
        }

        return field;
    }

    /// <summary>Whether the widget is one of the field's.</summary>
    public bool Shows(PdfField field, PdfDictionary widget)
    {
        object key = (object?)field.LongKids ?? field.Dictionary;
        if (!shown.TryGetValue(key, out HashSet<PdfDictionary>? widgets))
        {
            shown[key] = widgets = new(field.Widgets.Select(w => w.Dictionary), ReferenceEqualityComparer.Instance);
        }

        // A field that is its own widget may not be in the set of an array another field listed first.
        return widgets.Contains(widget) || (ReferenceEquals(field.Dictionary, widget) && field.Widgets is [var own, ..] && ReferenceEquals(own.Dictionary, widget));
    }

    /// <summary>The first field of the form's tree whose widgets include this one, or null.</summary>
    public PdfField? Owner(PdfDictionary widget)
    {
        if (owners is null)
        {
            owners = new(ReferenceEqualityComparer.Instance);
            HashSet<PdfArray> listed = new(ReferenceEqualityComparer.Instance);
            foreach (PdfField field in document.Form.GetAllFields())
            {
                foreach (PdfWidgetAnnotation own in field.WidgetsNotListed(listed))
                {
                    owners.TryAdd(own.Dictionary, field);
                }
            }
        }

        return owners.GetValueOrDefault(widget);
    }
}
