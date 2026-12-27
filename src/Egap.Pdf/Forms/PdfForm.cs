using System.Collections;

namespace Egap.Pdf;

/// <summary>
/// The interactive form (12.7): a thin view over the catalog's <c>/AcroForm</c> dictionary, whose <c>/Fields</c> are the roots
/// of the field tree. A document without one has no fields. Fields are read leniently: loops, entries that are not
/// dictionaries and trees deeper than 64 levels are skipped, as pdf.js and qpdf skip them.
/// </summary>
public sealed partial class PdfForm : IReadOnlyList<PdfField>
{
    /// <summary>How deep the field tree is followed.</summary>
    internal const int MaxDepth = 64;

    private readonly PdfDocument document;

    internal PdfForm(PdfDocument document)
    {
        this.document = document;
    }

    /// <summary>The <c>/AcroForm</c> dictionary, or <see langword="null"/> when the document has no form.</summary>
    public PdfDictionary? Dictionary => document.Catalog.Get<PdfDictionary>("AcroForm");

    /// <summary>Whether the document has a form, an <c>/AcroForm</c> dictionary.</summary>
    public bool Exists => Dictionary is not null;

    /// <summary>The number of top-level fields.</summary>
    public int Count => Roots().Count;

    /// <summary>The top-level field at an index, in <c>/Fields</c> order.</summary>
    public PdfField this[int index] => Roots()[index];

    /// <summary>
    /// Whether viewers are asked to draw the fields' appearances themselves (<c>/NeedAppearances</c>); false when missing.
    /// Setting false removes the entry.
    /// </summary>
    /// <exception cref="InvalidOperationException">Set on a document without a form.</exception>
    public bool NeedAppearances
    {
        get => Dictionary?.GetBool("NeedAppearances") ?? false;
        set => (Dictionary ?? throw new InvalidOperationException("The document has no form."))["NeedAppearances"] = value ? PdfBoolean.True : null;
    }

    /// <summary>The default appearance for fields that give none (<c>/DA</c>), such as <c>/Helv 0 Tf 0 g</c>.</summary>
    public string? DefaultAppearance => Dictionary?.GetText("DA");

    /// <summary>The default alignment for fields that give none (<c>/Q</c>); left when missing.</summary>
    public PdfTextAlignment Alignment => PdfField.AlignmentOf(Dictionary?.GetInt("Q"));

    /// <summary>The resources fields' appearances draw with (<c>/DR</c>), such as their fonts.</summary>
    public PdfDictionary? DefaultResources => Dictionary?.Get<PdfDictionary>("DR");

    /// <summary>The signature flags (<c>/SigFlags</c>): 1 when the document has signatures, 2 when it may only be appended to.</summary>
    public int SignatureFlags => (int)(Dictionary?.GetInt("SigFlags") ?? 0);

    /// <summary>Whether the form also has an XFA form (<c>/XFA</c>, 12.7.8).</summary>
    public bool HasXfa => Dictionary?.Get("XFA") is PdfStream or PdfArray;

    /// <summary>The XFA form, or <see langword="null"/> when there is none.</summary>
    public PdfXfa? Xfa => HasXfa ? new PdfXfa(document) : null;

    /// <summary>Every field of the tree, parents before their kids, in <c>/Fields</c> and <c>/Kids</c> order.</summary>
    public IReadOnlyList<PdfField> GetAllFields()
    {
        return [.. Walk(Roots())];
    }

    /// <summary>The terminal fields, those that hold values and have widgets, in tree order.</summary>
    public IReadOnlyList<PdfField> GetTerminalFields()
    {
        return [.. GetAllFields().Where(f => f.IsTerminal)];
    }

    /// <summary>The field with a fully qualified name, such as <c>order.customer.name</c>; false when there is none.</summary>
    public bool TryGetField(string fullName, out PdfField field)
    {
        ArgumentNullException.ThrowIfNull(fullName);
        field = GetAllFields().FirstOrDefault(f => f.FullName == fullName)!;
        return field is not null;
    }

    /// <summary>
    /// Resets fields to their default values, as a reset-form action does (12.7.6.3): each terminal field among
    /// <paramref name="fields"/> and their descendants, or every field when none are given, gets its <c>/DV</c> as its value,
    /// or no value when it has none (<c>Off</c> for buttons); list boxes lose their <c>/I</c> and text fields their rich text
    /// (<c>/RV</c>); appearances are brought in step. Signature fields and push buttons are left as they are, also when they
    /// are among <paramref name="fields"/>, so a reset never removes a signature.
    /// </summary>
    public void Reset(IEnumerable<PdfField>? fields = null)
    {
        IEnumerable<PdfField> chosen = fields is null ? GetTerminalFields() : Terminals(fields);
        using IDisposable data = PdfXfa.Batch(document);
        HashSet<PdfArray> listed = new(ReferenceEqualityComparer.Instance);
        foreach (PdfField field in chosen.Where(f => f is not (PdfSignatureField or PdfPushButtonField)).ToList())
        {
            PdfObject? reset = field.RawDefaultValue switch
            {
                PdfArray array => array.Clone(),
                PdfString or PdfName or PdfInteger or PdfReal or PdfBoolean => field.RawDefaultValue,
                _ => null,
            };
            field.Dictionary["V"] = reset ?? (field is PdfCheckBoxField or PdfRadioButtonField ? PdfName.Get("Off") : null);
            field.Dictionary.Remove("I");
            field.Dictionary.Remove("RV");
            // Widgets that fields share are drawn for the first of them only.
            IReadOnlyList<PdfWidgetAnnotation> own = field.WidgetsNotListed(listed);
            if (own.Count > 0 || field.LongKids is null)
            {
                field.UpdateWidgets(own);
            }

            Xfa?.Update(field);
        }
    }

    /// <summary>
    /// Flattens fields (Phase 2 Q13): their widgets' appearances are drawn into the pages' content and the fields and widgets
    /// removed; with no fields given, all of them, and the form itself. Missing appearances are drawn first, and all text and
    /// choice appearances are redrawn when <see cref="NeedAppearances"/> asks viewers to; hidden widgets are removed without
    /// being drawn. A widget whose text cannot be drawn keeps the appearance it has.
    /// </summary>
    /// <returns>How many widgets were drawn.</returns>
    public int Flatten(IEnumerable<PdfField>? fields = null)
    {
        if (Dictionary is null)
        {
            return 0;
        }

        List<PdfField> chosen = [.. fields is null ? GetTerminalFields() : Terminals(fields)];
        bool redraw = NeedAppearances;
        HashSet<PdfArray> listed = new(ReferenceEqualityComparer.Instance);
        Dictionary<PdfDictionary, PdfWidgetAnnotation> widgets = new(ReferenceEqualityComparer.Instance);
        foreach (PdfField field in chosen)
        {
            bool text = field is PdfTextField or PdfChoiceField;
            IReadOnlyList<PdfWidgetAnnotation> own = field.WidgetsNotListed(listed);
            foreach (PdfWidgetAnnotation widget in own)
            {
                widgets.TryAdd(widget.Dictionary, widget);
            }

            if (own.Count > 0 && ((redraw && text) || own.Any(w => w.GetAppearance() is null)))
            {
                try
                {
                    if (text)
                    {
                        Forms.FieldAppearance.Redraw(field, onlyMissing: !redraw, own);
                    }
                    else
                    {
                        field.UpdateWidgets(own);
                    }
                }
                catch (PdfException e)
                {
                    // A value in a damaged stream cannot be drawn; the widget keeps what it had.
                    document.Log.Add(PdfWarningCode.AppearanceNotDrawn, $"Field {field.FullName}'s appearance was not drawn: {e.Message}");
                }
            }
        }

        // Each widget goes with the page whose /Annots lists it; a widget on no page is only removed.
        int drawn = 0;
        for (int i = 0; i < document.Pages.Count; i++)
        {
            PdfPage page = document.Pages[i];
            List<PdfAnnotation> onPage = [.. page.Annotations.Where(a => widgets.ContainsKey(a.Dictionary))];
            drawn += Annotations.Flattener.Flatten(page, onPage, PdfFlattenFilter.All);
        }

        if (fields is null)
        {
            document.Catalog.Remove("AcroForm");
            return drawn;
        }

        foreach (PdfField field in chosen)
        {
            Detach(field);
        }

        return drawn;
    }

    /// <inheritdoc/>
    public IEnumerator<PdfField> GetEnumerator()
    {
        return Roots().GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return GetEnumerator();
    }

    private List<PdfField> Roots()
    {
        if (Dictionary?.Get<PdfArray>("Fields") is not PdfArray fields)
        {
            return [];
        }

        List<PdfField> roots = [];
        HashSet<PdfDictionary> seen = new(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < fields.Count; i++)
        {
            if (fields.Get(i) is PdfDictionary field && seen.Add(field))
            {
                roots.Add(PdfField.Create(field, fields[i] as PdfReference, null, document, [field]));
            }
        }

        return roots;
    }

    /// <summary>Takes a field out of its parent's <c>/Kids</c>, or <c>/Fields</c>, and then any parent left without kids.</summary>
    private void Detach(PdfField field)
    {
        for (PdfField? node = field; node is not null; node = node.Parent)
        {
            PdfArray? siblings = node.Parent is PdfField parent ? parent.Dictionary.Get<PdfArray>("Kids") : Dictionary?.Get<PdfArray>("Fields");
            if (siblings is null)
            {
                return;
            }

            bool removed = false;
            for (int i = siblings.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(siblings.Get(i), node.Dictionary))
                {
                    siblings.RemoveAt(i);
                    removed = true;
                }
            }

            // A /Parent that does not list the field leaves it where it is listed: in /Fields.
            if (!removed && node.Parent is not null && Dictionary?.Get<PdfArray>("Fields") is PdfArray fields)
            {
                for (int i = fields.Count - 1; i >= 0; i--)
                {
                    if (ReferenceEquals(fields.Get(i), node.Dictionary))
                    {
                        fields.RemoveAt(i);
                    }
                }

                return;
            }

            if (siblings.Count > 0 || node.Parent is null)
            {
                return;
            }
        }
    }

    /// <summary>Of the fields and those below them, the terminal ones, each once.</summary>
    private static IEnumerable<PdfField> Terminals(IEnumerable<PdfField> fields)
    {
        return Walk(fields).Where(f => f.IsTerminal);
    }

    /// <summary>
    /// The fields and all below them, parents before their kids, each field dictionary once: a field that several parents
    /// list is not followed again, so the walk is no longer than the file.
    /// </summary>
    private static IEnumerable<PdfField> Walk(IEnumerable<PdfField> fields)
    {
        HashSet<PdfDictionary> visited = new(ReferenceEqualityComparer.Instance);
        Stack<PdfField> pending = new(fields.Reverse());
        HashSet<PdfArray>? followed = null;
        while (pending.TryPop(out PdfField? field))
        {
            if (!visited.Add(field.Dictionary))
            {
                continue;
            }

            yield return field;

            // A long /Kids array that an earlier field shares was followed there, and holds nothing more.
            if (field.LongKidsFollowed is PdfArray shared && !(followed ??= new(ReferenceEqualityComparer.Instance)).Add(shared))
            {
                continue;
            }

            IReadOnlyList<PdfField> kids = field.KidsExcept(visited);
            for (int i = kids.Count - 1; i >= 0; i--)
            {
                pending.Push(kids[i]);
            }
        }
    }
}
