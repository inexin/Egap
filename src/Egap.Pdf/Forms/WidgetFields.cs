namespace Egap.Pdf.Forms;

/// <summary>
/// The fields of many widgets, for one pass over them such as a render: each field's widgets are listed once, and the form
/// is walked once at most for the widgets no <c>/Parent</c> leads to. It reads the document as it is when first asked, so
/// it does not outlive the pass.
/// </summary>
internal sealed class WidgetFields(PdfDocument document)
{
    private readonly Dictionary<PdfDictionary, PdfField> fields = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PdfDictionary, HashSet<PdfDictionary>> shown = new(ReferenceEqualityComparer.Instance);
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
        if (!shown.TryGetValue(field.Dictionary, out HashSet<PdfDictionary>? widgets))
        {
            shown[field.Dictionary] = widgets = new(field.Widgets.Select(w => w.Dictionary), ReferenceEqualityComparer.Instance);
        }

        return widgets.Contains(widget);
    }

    /// <summary>The first field of the form's tree whose widgets include this one, or null.</summary>
    public PdfField? Owner(PdfDictionary widget)
    {
        if (owners is null)
        {
            owners = new(ReferenceEqualityComparer.Instance);
            foreach (PdfField field in document.Form.GetAllFields())
            {
                foreach (PdfWidgetAnnotation own in field.Widgets)
                {
                    owners.TryAdd(own.Dictionary, field);
                }
            }
        }

        return owners.GetValueOrDefault(widget);
    }
}
