namespace Egap.Pdf;

/// <summary>Filling a form from <see cref="PdfFormData"/>, and taking its values out as form data.</summary>
public sealed partial class PdfForm
{
    /// <summary>
    /// Fills fields from form data through the typed setters, so each widget is redrawn and XFA data follows. Names are
    /// matched to fully qualified field names; names the form does not have are skipped and listed in
    /// <see cref="PdfFormImportResult.Unknown"/>. Read-only fields are set too, unless
    /// <see cref="PdfFormImportOptions.SkipReadOnly"/> says not to, and listed in <see cref="PdfFormImportResult.ReadOnly"/>.
    /// </summary>
    /// <remarks>
    /// An empty value clears a field: no text, a check box off, no radio button or option selected. A check box or radio
    /// group takes one of its on states, or an export value from its <c>/Opt</c>; a list box that allows several takes several
    /// values, or one value with a line per option as tab-delimited text holds them. A value a field cannot take, such as an
    /// option a combo box does not have or text over its maximum length, is left out and listed in
    /// <see cref="PdfFormImportResult.Rejected"/>. So is a value for a field that shares its widgets with others already
    /// filled, once one import has redrawn about 100,000 shared widgets again.
    /// </remarks>
    public PdfFormImportResult ImportData(PdfFormData data, PdfFormImportOptions? options = null)
    {
        const int MaxWidgetsDrawnAgain = 100_000;
        ArgumentNullException.ThrowIfNull(data);
        options ??= new PdfFormImportOptions();
        if (options.Record < 0 || options.Record >= data.Records.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.Record, $"The data has {data.Records.Count} records.");
        }

        Dictionary<string, PdfField> byName = [];
        foreach (PdfField field in GetAllFields())
        {
            byName.TryAdd(field.FullName, field);
        }

        List<string> filled = [];
        List<string> unknown = [];
        List<string> readOnly = [];
        List<string> rejected = [];
        // Fields that share one long /Kids array each draw all its widgets when set; only so many are drawn again.
        HashSet<PdfArray>? drawn = null;
        long again = 0;
        using IDisposable xfa = PdfXfa.Batch(document);
        foreach (PdfFormValue value in data.Records[options.Record])
        {
            if (!byName.TryGetValue(value.Name, out PdfField? field) || !field.IsTerminal)
            {
                unknown.Add(value.Name);
                continue;
            }

            if (field.IsReadOnly)
            {
                readOnly.Add(value.Name);
                if (options.SkipReadOnly)
                {
                    continue;
                }
            }

            if (field.LongKids is PdfArray kids && !(drawn ??= new(ReferenceEqualityComparer.Instance)).Add(kids) && (again += kids.Count) > MaxWidgetsDrawnAgain)
            {
                rejected.Add(value.Name);
            }
            else if (Set(field, value))
            {
                filled.Add(value.Name);
            }
            else
            {
                rejected.Add(value.Name);
            }
        }

        return new PdfFormImportResult(filled, unknown, readOnly, rejected);
    }

    /// <summary>Reads form data from bytes, in any format <see cref="PdfFormData"/> reads, and fills fields from it.</summary>
    /// <exception cref="PdfException">The data cannot be read.</exception>
    public PdfFormImportResult ImportData(ReadOnlyMemory<byte> data, PdfFormImportOptions? options = null)
    {
        return ImportData(PdfFormData.Read(data), options);
    }

    /// <summary>Reads form data from a stream, in any format <see cref="PdfFormData"/> reads, and fills fields from it.</summary>
    /// <exception cref="PdfException">The data cannot be read.</exception>
    public PdfFormImportResult ImportData(Stream data, PdfFormImportOptions? options = null)
    {
        return ImportData(PdfFormData.Read(data), options);
    }

    /// <summary>
    /// The values of terminal fields as form data: those given and the terminal fields below them, or every terminal field
    /// not marked <see cref="PdfFieldFlags.NoExport"/>. Push buttons and signatures have no value and are left out. A check
    /// box or radio group gives its state, <c>Off</c> when none is on (its <c>/Opt</c> export value when it has one); a list
    /// box its selected values; a field without a value an empty one.
    /// </summary>
    public PdfFormData ExportData(IEnumerable<PdfField>? fields = null)
    {
        IEnumerable<PdfField> chosen = fields is null
            ? GetTerminalFields().Where(f => !f.Flags.HasFlag(PdfFieldFlags.NoExport))
            : Terminals(fields);
        PdfFormData data = new();
        foreach (PdfField field in chosen)
        {
            if (Get(field) is PdfFormValue value)
            {
                data.Fields.Add(value);
            }
        }

        return data;
    }

    /// <summary>
    /// Writes the values of terminal fields to a stream in a format; see <see cref="ExportData(IEnumerable{PdfField}?)"/> for
    /// which fields and values. <paramref name="fileName"/>, the PDF the data belongs to, goes in FDF's <c>/F</c> and XFDF's
    /// <c>&lt;f href&gt;</c>.
    /// </summary>
    public void ExportData(Stream stream, PdfFormDataFormat format, IEnumerable<PdfField>? fields = null, string? fileName = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        PdfFormData data = ExportData(fields);
        data.FileName = fileName;
        data.Write(stream, format);
    }

    /// <summary>A field's value as form data; null for fields that hold none.</summary>
    private static PdfFormValue? Get(PdfField field)
    {
        string name = field.FullName;
        return field switch
        {
            PdfTextField text => new PdfFormValue(name, text.Value ?? ""),
            PdfCheckBoxField box => new PdfFormValue(name, ExportState(field, box.Value ?? "Off")) { IsName = true },
            PdfRadioButtonField radio => new PdfFormValue(name, ExportState(field, radio.Value ?? "Off")) { IsName = true },
            PdfComboBoxField combo => new PdfFormValue(name, combo.Value ?? ""),
            PdfListBoxField list => new PdfFormValue(name, list.Values),
            _ => null,
        };
    }

    /// <summary>A button's state, or its export value when <c>/Opt</c> names the widgets' states by index (12.7.5.2.3).</summary>
    private static string ExportState(PdfField field, string state)
    {
        if (state != "Off" && ButtonOptions(field) is { } options && int.TryParse(state, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int index)
            && index < options.Count && options[index] is string export)
        {
            return export;
        }

        return state;
    }

    /// <summary>A check box's or radio group's <c>/Opt</c>: one export value per widget, or null when it has none.</summary>
    private static List<string?>? ButtonOptions(PdfField field)
    {
        if (field.Dictionary.Get<PdfArray>("Opt") is not PdfArray options)
        {
            return null;
        }

        return [.. Enumerable.Range(0, options.Count).Select(i => options.Get<PdfString>(i)?.ToText())];
    }

    /// <summary>Sets one field's value through its typed setter; false when the field cannot take it.</summary>
    private static bool Set(PdfField field, PdfFormValue value)
    {
        IReadOnlyList<string> values = value.Values;
        string? one = values.Count > 0 && values[0].Length > 0 ? values[0] : null;
        try
        {
            switch (field)
            {
                case PdfTextField text:
                    text.SetValue(one, updateData: true);
                    return true;
                case PdfCheckBoxField box:
                    string? on = one is null or "Off" ? null : ButtonState(box, one, box.States);
                    if (one is not null and not "Off" && on is null)
                    {
                        return false;
                    }

                    box.SetState(on);
                    return true;
                case PdfRadioButtonField radio:
                    string? selected = one is null or "Off" ? null : ButtonState(radio, one, radio.Options);
                    if (one is not null and not "Off" && selected is null)
                    {
                        return false;
                    }

                    radio.SetValue(selected, updateData: true);
                    return true;
                case PdfComboBoxField combo:
                    combo.SetValue(one, updateData: true);
                    return true;
                case PdfListBoxField list:
                    List<string> chosen = [.. values.Where(v => v.Length > 0)];
                    if (chosen.Count == 1 && chosen[0].Contains('\n', StringComparison.Ordinal) && !list.Options.Any(o => o.ExportValue == chosen[0]))
                    {
                        chosen = [.. chosen[0].Split('\n').Select(v => v.TrimEnd('\r')).Where(v => v.Length > 0)];
                    }

                    list.Select(chosen);
                    return true;
                default:
                    return false;
            }
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// The on state a button value names: the state of the widget whose <c>/Opt</c> export value it is, as export writes it,
    /// else the state itself. Export values are looked at first, as they are often numbers, as the states are.
    /// </summary>
    private static string? ButtonState(PdfField field, string value, IReadOnlyList<string> states)
    {
        if (ButtonOptions(field) is { } options)
        {
            IReadOnlyList<PdfWidgetAnnotation> widgets = field.Widgets;
            for (int i = 0; i < options.Count && i < widgets.Count; i++)
            {
                if (options[i] == value && PdfField.WidgetOnState(widgets[i]) is string state)
                {
                    return state;
                }
            }
        }

        return states.Contains(value) ? value : null;
    }
}

/// <summary>How <see cref="PdfForm.ImportData(PdfFormData, PdfFormImportOptions?)"/> fills a form.</summary>
public sealed record PdfFormImportOptions
{
    /// <summary>Whether read-only fields are left as they are. False by default: they are set, and listed in the result.</summary>
    public bool SkipReadOnly { get; init; }

    /// <summary>Which record of the data to fill from, for tab-delimited text of several; the first by default.</summary>
    public int Record { get; init; }
}

/// <summary>What <see cref="PdfForm.ImportData(PdfFormData, PdfFormImportOptions?)"/> did, by fully qualified field name.</summary>
/// <param name="Filled">The fields set.</param>
/// <param name="Unknown">Names in the data that are not terminal fields of the form; they were skipped.</param>
/// <param name="ReadOnly">Read-only fields named in the data: set, or skipped with <see cref="PdfFormImportOptions.SkipReadOnly"/>.</param>
/// <param name="Rejected">Fields whose value they could not take, such as an option a combo box does not have; left as they were.</param>
public sealed record PdfFormImportResult(IReadOnlyList<string> Filled, IReadOnlyList<string> Unknown, IReadOnlyList<string> ReadOnly, IReadOnlyList<string> Rejected);
