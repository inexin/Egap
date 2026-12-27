namespace Egap.Pdf.Signatures;

/// <summary>
/// Finds or makes the signature field a signature goes into (ISO 32000-2, 12.7.5.5): an existing unsigned signature field
/// of that name, or a new invisible one, its own widget on the first page, added to the form; the form's
/// <c>/SigFlags</c> get SignaturesExist and AppendOnly (12.7.3).
/// </summary>
internal static class SignatureFields
{
    /// <summary>
    /// Puts the signature dictionary into the field <paramref name="fieldName"/>, made when missing, and returns its
    /// dictionary. With an appearance, a new field's widget goes on the appearance's page and rectangle, and any field's
    /// widgets get the appearance as their normal appearance (an existing field keeps its own places). What it changes is
    /// noted in <paramref name="undo"/>, to be run last first when signing fails.
    /// </summary>
    /// <exception cref="ArgumentException">A field of that name exists but is not a signature field, or is signed already.</exception>
    public static void Attach(PdfDocument document, string fieldName, PdfReference signature, List<Action> undo, PdfSignatureAppearance? appearance = null, Func<PdfReference>? drawAppearance = null)
    {
        PdfDictionary form = Form(document, undo);
        PdfDictionary field;
        List<PdfDictionary> widgets = [];
        if (document.Form.TryGetField(fieldName, out PdfField existing))
        {
            if (existing is not PdfSignatureField signatureField)
            {
                throw new ArgumentException($"The field '{fieldName}' is not a signature field.", nameof(fieldName));
            }

            if (signatureField.IsSigned)
            {
                throw new ArgumentException($"The field '{fieldName}' is signed already; sign into a new field.", nameof(fieldName));
            }

            field = signatureField.Dictionary;

            // The look belongs on the annotations that show the field, which are its kids when the two are not merged.
            widgets = [.. signatureField.Widgets.Select(w => w.Dictionary)];
        }
        else
        {
            if (fieldName.Contains('.', StringComparison.Ordinal))
            {
                throw new ArgumentException("A new signature field's name cannot contain a period, which separates the names of nested fields.", nameof(fieldName));
            }

            int pageIndex = appearance?.PageIndex ?? 0;
            if (pageIndex >= document.Pages.Count)
            {
                throw new ArgumentException(document.Pages.Count == 0 ? "A document without pages cannot hold a signature field." : $"The document has no page {pageIndex}.", nameof(appearance));
            }

            PdfPage page = document.Pages[pageIndex];
            PdfRectangle rectangle = appearance?.PageRectangle(page) ?? new PdfRectangle(0, 0, 0, 0);
            field = new PdfDictionary
            {
                ["FT"] = PdfName.Get("Sig"),
                ["T"] = PdfString.FromText(fieldName),
                ["Type"] = PdfName.Get("Annot"),
                ["Subtype"] = PdfName.Get("Widget"),
                ["Rect"] = appearance is null
                    ? new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(0), new PdfInteger(0) }
                    : new PdfArray { new PdfReal(rectangle.Left), new PdfReal(rectangle.Bottom), new PdfReal(rectangle.Right), new PdfReal(rectangle.Top) },

                // Print and Locked (12.5.3): an invisible signature still prints nothing, and no one moves it.
                ["F"] = new PdfInteger(132),
            };
            if (page.Reference is { } pageReference)
            {
                field["P"] = pageReference;
            }

            PdfReference reference = document.Objects.Add(field);
            undo.Add(() => document.Objects.Remove(reference));
            field = (PdfDictionary)document.Objects[reference];
            Append(page.Dictionary, "Annots", reference, undo);
            Append(form, "Fields", reference, undo);
        }

        if (drawAppearance is not null)
        {
            PdfReference drawn = document.DrawApart(drawAppearance, undo);
            foreach (PdfDictionary widget in widgets.Count > 0 ? widgets : [field])
            {
                Set(widget, "AP", new PdfDictionary { ["N"] = drawn }, undo);
            }
        }

        Set(field, "V", signature, undo);
        Set(form, "SigFlags", new PdfInteger((form.GetInt("SigFlags") ?? 0) | 3), undo);
    }

    /// <summary>Sets an entry and notes how to put back what was there.</summary>
    internal static void Set(PdfDictionary dictionary, string key, PdfObject value, List<Action> undo)
    {
        PdfObject? old = dictionary[key];
        dictionary[key] = value;
        undo.Add(() => dictionary[key] = old);
    }

    private static void Append(PdfDictionary dictionary, string key, PdfReference item, List<Action> undo)
    {
        if (dictionary.Get<PdfArray>(key) is PdfArray array)
        {
            array.Add(item);
            undo.Add(() => array.RemoveAt(array.Count - 1));
        }
        else
        {
            Set(dictionary, key, new PdfArray { item }, undo);
        }
    }

    /// <summary>The catalog's interactive form, made as an indirect dictionary when missing.</summary>
    private static PdfDictionary Form(PdfDocument document, List<Action> undo)
    {
        if (document.Catalog.Get<PdfDictionary>("AcroForm") is PdfDictionary form)
        {
            return form;
        }

        PdfReference made = document.Objects.Add(new PdfDictionary { ["Fields"] = new PdfArray() });
        undo.Add(() => document.Objects.Remove(made));
        Set(document.Catalog, "AcroForm", made, undo);
        return document.Catalog.Get<PdfDictionary>("AcroForm")!;
    }
}
