using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Egap.Pdf;

/// <summary>
/// The XFA form of a document (12.7.8, hub Q7): the form's <c>/XFA</c>, one XDP stream or an array of named packets. Egap
/// keeps it on save as it is, reads its packets, and keeps the <c>datasets</c> packet in step with the AcroForm field
/// values: setting a field's value writes it into the data too. A static XFA form converts to a plain AcroForm with
/// <see cref="ConvertToAcroForm"/>; a dynamic one, which has no AcroForm fields of its own to fall back on, is reported by
/// <see cref="IsDynamic"/> and not converted.
/// </summary>
/// <remarks>
/// A field maps to the data by its fully qualified name, as XFA forms name their AcroForm fields
/// (<c>form1[0].page1[0].name[0]</c>): each part is an element of that name, the n-th of its siblings with that name,
/// below <c>xfa:data</c>; unnamed subforms (<c>#subform[0]</c>) and the template's areas bind no data and are skipped.
/// XML is read with DTDs prohibited and no external resolution; XML nested deeper than 1000 elements is not read.
/// </remarks>
public sealed partial class PdfXfa
{
    private static readonly XNamespace DataNamespace = "http://www.xfa.org/schema/xfa-data/1.0/";

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PdfStream, XElement?> Templates = [];

    /// <summary>The documents whose fields are being filled many at a time, with their data parsed; see <see cref="Batch"/>.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PdfDocument, DataBatch> Batches = [];

    private readonly PdfDocument document;

    internal PdfXfa(PdfDocument document)
    {
        this.document = document;
    }

    /// <summary>
    /// Whether the form is dynamic: the catalog's <c>/NeedsRendering</c> is true, or the AcroForm has no fields to show
    /// without the XFA. Dynamic forms are kept but not converted.
    /// </summary>
    public bool IsDynamic => document.Catalog.GetBool("NeedsRendering") == true || document.Form.Count == 0;

    /// <summary>The packet names in order, such as <c>preamble</c>, <c>config</c>, <c>template</c> and <c>datasets</c>.</summary>
    public IReadOnlyList<string> PacketNames
    {
        get
        {
            return Value switch
            {
                PdfArray array => [.. Enumerable.Range(0, array.Count / 2).Select(i => array.GetText(2 * i) ?? "")],
                PdfStream stream => Load(Text(stream))?.Root?.Elements().Select(e => e.Name.LocalName).ToList() ?? [],
                _ => [],
            };
        }
    }

    private PdfObject? Value => document.Form.Dictionary?.Get("XFA");

    /// <summary>A packet's XML as text, or <see langword="null"/> when there is no packet of that name.</summary>
    public string? GetPacket(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        switch (Value)
        {
            case PdfArray array:
                for (int i = 0; i + 1 < array.Count; i += 2)
                {
                    if (array.GetText(i) == name && array.Get<PdfStream>(i + 1) is PdfStream stream)
                    {
                        return Text(stream);
                    }
                }

                return null;
            case PdfStream whole:
                return Load(Text(whole))?.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.ToString(SaveOptions.DisableFormatting);
            default:
                return null;
        }
    }

    /// <summary>The <c>datasets</c> packet: the form's data as XML, for export. <see langword="null"/> when there is none.</summary>
    public string? GetDatasets()
    {
        return GetPacket("datasets");
    }

    /// <summary>
    /// The value the data holds for a field, by the field's fully qualified name; <see langword="null"/> when the data has no
    /// element for it. A list box's several selections are given a line each.
    /// </summary>
    public string? GetDataValue(string fieldName)
    {
        ArgumentNullException.ThrowIfNull(fieldName);
        return Datasets() is XDocument datasets && Find(datasets, fieldName, create: false) is XElement element
            ? Selections(element) is { } several ? string.Join('\n', several) : element.Value
            : null;
    }

    /// <summary>
    /// Writes a value into the data for a field, by its fully qualified name, making the elements on its path when they are
    /// missing. Field setters call this already; it is for data without a field.
    /// </summary>
    /// <returns>Whether the data took it: false when there is no datasets packet or the name maps to no data.</returns>
    public bool SetDataValue(string fieldName, string? value)
    {
        ArgumentNullException.ThrowIfNull(fieldName);
        if (Datasets() is not XDocument datasets || Find(datasets, fieldName, create: true) is not XElement element)
        {
            return false;
        }

        element.RemoveNodes();
        if (value is not null)
        {
            element.Value = XmlText(value);
        }

        WriteDatasets(datasets);
        return true;
    }

    /// <summary>
    /// Converts a static XFA form to a plain AcroForm (hub Q7): each field whose data holds a different value takes the data's
    /// value, then <c>/XFA</c> and the catalog's <c>/NeedsRendering</c> are removed.
    /// </summary>
    /// <returns>Whether it was converted: false for a dynamic form, which is left as it is.</returns>
    public bool ConvertToAcroForm()
    {
        if (IsDynamic)
        {
            return false;
        }

        if (Datasets() is XDocument datasets)
        {
            foreach (PdfField field in document.Form.GetTerminalFields())
            {
                if (Find(datasets, field.FullName, create: false) is not XElement element)
                {
                    continue;
                }

                if (field is PdfListBoxField list)
                {
                    Import(list, Selections(element) ?? (element.HasElements ? null : [element.Value]));
                }
                else if (!element.HasElements)
                {
                    (string On, string? Off, string? Neutral)? items = CheckItems(field);
                    if (element.Value != Current(field, items))
                    {
                        Import(field, element.Value, items);
                    }
                }
            }
        }

        document.Form.Dictionary!.Remove("XFA");
        document.Catalog.Remove("NeedsRendering");
        return true;
    }

    /// <summary>
    /// Until the returned object is disposed, the document's data is parsed once, changed in place and written once, at the
    /// end, so filling many fields does not read and write the whole of it for each.
    /// </summary>
    internal static IDisposable Batch(PdfDocument document)
    {
        if (Batches.TryGetValue(document, out _))
        {
            return new DataBatch(null);
        }

        DataBatch batch = new(document);
        Batches.Add(document, batch);
        return batch;
    }

    /// <summary>Writes a field's value into the data, after a setter changed it.</summary>
    internal void Update(PdfField field)
    {
        if (Value is null || Datasets() is not XDocument datasets)
        {
            return;
        }

        // Elements are made only for names an XFA form gives its fields, with an index on every part; a field of another
        // naming updates data that is already there, if any.
        bool xfaName = field.FullName.Split('.').All(part => part.StartsWith('#') || PartPattern().Match(part).Groups["index"].Success);
        if (Find(datasets, field.FullName, create: xfaName) is XElement element)
        {
            element.RemoveNodes();
            if (field is PdfListBoxField { Values: { Count: > 1 } selected })
            {
                // Several selections are a <value> element each.
                element.Add(selected.Select(v => new XElement("value", XmlText(v))));
            }
            else if (Current(field, CheckItems(field)) is string value)
            {
                element.Value = XmlText(value);
            }

            WriteDatasets(datasets);
        }
    }

    /// <summary>
    /// A field's value as XFA data holds it: text, a check box's on or off value from the template (else its on state, or 0),
    /// a radio group's state, a choice's export value.
    /// </summary>
    private static string? Current(PdfField field, (string On, string? Off, string? Neutral)? items)
    {
        return field switch
        {
            PdfTextField text => text.Value,
            PdfCheckBoxField box => box.IsChecked ? items?.On ?? box.Value : items?.Off ?? "0",
            PdfRadioButtonField radio => radio.Value,
            PdfChoiceField choice => choice.Values.Count > 0 ? choice.Values[0] : null,
            _ => null,
        };
    }

    /// <summary>The <c>&lt;value&gt;</c> children that hold a list box's several selections; null when the element is not such.</summary>
    private static List<string>? Selections(XElement element)
    {
        return element.HasElements && element.Elements().All(e => e.Name.LocalName == "value") ? [.. element.Elements().Select(e => e.Value)] : null;
    }

    /// <summary>Selects what the data holds, when the list box can take all of it and it is not selected already.</summary>
    private static void Import(PdfListBoxField list, List<string>? values)
    {
        if (values is null)
        {
            return;
        }

        values = [.. values.Where(v => v.Length > 0).Distinct()];
        HashSet<string> options = new(list.Options.Select(o => o.ExportValue), StringComparer.Ordinal);
        if (!list.Values.ToHashSet().SetEquals(values) && values.All(options.Contains) && (values.Count <= 1 || list.IsMultiSelect))
        {
            list.Select(values, updateData: false);
        }
    }

    /// <summary>Sets a field from the data without writing the data back.</summary>
    private static void Import(PdfField field, string value, (string On, string? Off, string? Neutral)? items)
    {
        try
        {
            switch (field)
            {
                case PdfTextField text:
                    text.SetValue(value, updateData: false);
                    break;
                case PdfCheckBoxField box:
                    // A value that says neither on nor off leaves the box as it is.
                    if (Checked(box, value, items) is bool check)
                    {
                        box.SetChecked(check, updateData: false);
                    }

                    break;
                case PdfRadioButtonField radio when radio.Options.Contains(value):
                    radio.SetValue(value, updateData: false);
                    break;
                case PdfComboBoxField combo when combo.IsEditable || combo.Options.Any(o => o.ExportValue == value):
                    combo.SetValue(value, updateData: false);
                    break;
            }
        }
        catch (ArgumentException)
        {
            // Data a field cannot take, such as text past its maximum length, leaves the field as it was.
        }
    }

    private static bool? Checked(PdfCheckBoxField box, string value, (string On, string? Off, string? Neutral)? items)
    {
        if (items is (string on, var off, var neutral))
        {
            return value == on ? true : value.Length == 0 || value == off || value == neutral || (off is null && value is "0" or "Off") ? false : null;
        }

        if (value is "" or "0" or "Off")
        {
            return false;
        }

        // 1 is XFA's on value where the template names none.
        bool named = value == "1" || box.States.Contains(value)
            || (box.Dictionary.Get<PdfArray>("Opt") is PdfArray options && Enumerable.Range(0, options.Count).Any(i => options.GetText(i) == value));
        return named ? true : null;
    }

    /// <summary>
    /// A check box's on, off and neutral values from its field in the template packet (<c>&lt;items&gt;</c>, in that order);
    /// null for other fields, and when the template does not give them.
    /// </summary>
    private (string On, string? Off, string? Neutral)? CheckItems(PdfField field)
    {
        if (field is not PdfCheckBoxField || Template() is not XElement node)
        {
            return null;
        }

        foreach (string part in field.FullName.Split('.'))
        {
            Match match = PartPattern().Match(part);
            string name = match.Groups["name"].Value;
            if (!match.Success || name.Length == 0 || name.StartsWith('#'))
            {
                continue;
            }

            int index = match.Groups["index"].Success ? int.Parse(match.Groups["index"].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
            List<XElement> named = [.. Named(node, name)];
            if (named.Count > 0)
            {
                // A repeating subform is written once in the template, whatever the index.
                node = named[index < named.Count ? index : 0];
            }
        }

        if (node.Name.LocalName != "field")
        {
            return null;
        }

        List<XElement> lists = [.. node.Elements().Where(e => e.Name.LocalName == "items")];
        XElement? items = lists.FirstOrDefault(e => (string?)e.Attribute("save") == "1") ?? lists.FirstOrDefault();
        List<string> values = items?.Elements().Take(3).Select(e => e.Value).ToList() ?? [];
        return values.Count > 0 ? (values[0], values.ElementAtOrDefault(1), values.ElementAtOrDefault(2)) : null;
    }

    /// <summary>The template's nodes of a name below a node, looking through containers that have no name.</summary>
    private static IEnumerable<XElement> Named(XElement node, string name)
    {
        Stack<XElement> pending = new(node.Elements().Reverse());
        while (pending.TryPop(out XElement? child))
        {
            if (child.Name.LocalName is not ("subform" or "subformSet" or "area" or "exclGroup" or "field"))
            {
                continue;
            }

            string? called = (string?)child.Attribute("name");
            if (called == name)
            {
                yield return child;
            }
            else if (called is null || child.Name.LocalName is "area" or "subformSet")
            {
                foreach (XElement inner in child.Elements().Reverse())
                {
                    pending.Push(inner);
                }
            }
        }
    }

    /// <summary>The template packet's root element, read once for each stream it is in.</summary>
    private XElement? Template()
    {
        PdfStream? stream = Value switch
        {
            PdfStream whole => whole,
            PdfArray array => Enumerable.Range(0, array.Count / 2).Where(i => array.GetText(2 * i) == "template")
                .Select(i => array.Get<PdfStream>((2 * i) + 1)).FirstOrDefault(),
            _ => null,
        };
        if (stream is null)
        {
            return null;
        }

        if (!Templates.TryGetValue(stream, out XElement? template))
        {
            try
            {
                XElement? root = Load(Text(stream))?.Root;
                template = Value is PdfStream ? root?.Elements().FirstOrDefault(e => e.Name.LocalName == "template") : root;
            }
            catch (PdfException)
            {
                // A template in a damaged stream gives no values.
                template = null;
            }

            Templates.AddOrUpdate(stream, template);
        }

        return template;
    }

    private XDocument? Datasets()
    {
        if (Batches.TryGetValue(document, out DataBatch? batch))
        {
            if (!batch.Read)
            {
                batch.Datasets = ReadDatasets();
                batch.Read = true;
            }

            return batch.Datasets;
        }

        return ReadDatasets();
    }

    private XDocument? ReadDatasets()
    {
        try
        {
            return GetDatasets() is string xml ? Load(xml) : null;
        }
        catch (PdfException)
        {
            // Data in a damaged stream is left alone; reading the packet itself reports the damage.
            return null;
        }
    }

    /// <summary>
    /// XML parsed with DTDs prohibited and no external resolution; null when it is not well formed or nested too deeply.
    /// </summary>
    private static XDocument? Load(string xml)
    {
        try
        {
            using XmlReader reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            XDocument document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            return document.Root is XElement root && Forms.XmlDepth.TooDeep(root) ? null : document;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>
    /// The data element for a field name, below <c>xfa:data</c>; null when the name has no data part or the data has no
    /// element for it. A named part with no element of its own is skipped, as for a subform that binds no data (such as
    /// a page). When asked to make it, a missing element is made along the full path.
    /// </summary>
    private static XElement? Find(XDocument datasets, string fieldName, bool create)
    {
        if (datasets.Root?.Element(DataNamespace + "data") is not XElement data)
        {
            return null;
        }

        List<(XName Name, int Index)> parts = [];
        foreach (string part in fieldName.Split('.'))
        {
            Match match = PartPattern().Match(part);
            string name = match.Groups["name"].Value;
            if (!match.Success || name.Length == 0 || name.StartsWith('#'))
            {
                continue;
            }

            try
            {
                parts.Add((XName.Get(XmlConvert.VerifyNCName(name)), match.Groups["index"].Success ? int.Parse(match.Groups["index"].Value, System.Globalization.CultureInfo.InvariantCulture) : 0));
            }
            catch (XmlException)
            {
                return null;
            }
        }

        if (parts.Count == 0)
        {
            return null;
        }

        // Greedily: each part with an element descends, one without is skipped; the last part must have one.
        XElement? found = data;
        for (int i = 0; i < parts.Count && found is not null; i++)
        {
            XElement? next = found.Elements(parts[i].Name).ElementAtOrDefault(parts[i].Index);
            found = next ?? (i < parts.Count - 1 ? found : null);
        }

        if (found is not null || !create)
        {
            return found;
        }

        XElement at = data;
        foreach ((XName name, int index) in parts)
        {
            List<XElement> siblings = [.. at.Elements(name)];
            if (index < siblings.Count)
            {
                at = siblings[index];
            }
            else if (index == siblings.Count && index < 10_000)
            {
                XElement made = new(name);
                at.Add(made);
                at = made;
            }
            else
            {
                return null;
            }
        }

        return at;
    }

    private void WriteDatasets(XDocument datasets)
    {
        if (Batches.TryGetValue(document, out DataBatch? batch))
        {
            batch.Changed = true;
            return;
        }

        string xml = datasets.Root!.ToString(SaveOptions.DisableFormatting);
        switch (Value)
        {
            case PdfArray array:
                for (int i = 0; i + 1 < array.Count; i += 2)
                {
                    if (array.GetText(i) == "datasets" && array.Get<PdfStream>(i + 1) is PdfStream stream)
                    {
                        stream.SetDecodedBytes(Encoding.UTF8.GetBytes(xml));
                        return;
                    }
                }

                break;
            case PdfStream whole:
                // A whole XDP is written back from its parse: the other packets keep their content, not their exact bytes.
                if (Load(Text(whole)) is XDocument xdp && xdp.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "datasets") is XElement old)
                {
                    // Detached first, so that the element is moved and not copied.
                    XElement root = datasets.Root;
                    root.Remove();
                    old.ReplaceWith(root);
                    whole.SetDecodedBytes(Encoding.UTF8.GetBytes(xdp.ToString(SaveOptions.DisableFormatting)));
                }

                break;
        }
    }

    /// <summary>Text with the characters XML cannot hold, such as most control characters, left out.</summary>
    private static string XmlText(string value)
    {
        StringBuilder kept = new(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            if (XmlConvert.IsXmlChar(value[i]))
            {
                kept.Append(value[i]);
            }
            else if (i + 1 < value.Length && XmlConvert.IsXmlSurrogatePair(value[i + 1], value[i]))
            {
                kept.Append(value, i, 2);
                i++;
            }
        }

        return kept.ToString();
    }

    private static string Text(PdfStream stream)
    {
        byte[] bytes = stream.GetDecodedBytes();
        return bytes is [0xEF, 0xBB, 0xBF, ..] ? Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3) : Encoding.UTF8.GetString(bytes);
    }

    /// <summary>The data of one document while its fields are filled; the outermost one writes it when disposed.</summary>
    private sealed class DataBatch(PdfDocument? document) : IDisposable
    {
        public XDocument? Datasets { get; set; }

        public bool Read { get; set; }

        public bool Changed { get; set; }

        public void Dispose()
        {
            if (document is null || !Batches.Remove(document))
            {
                return;
            }

            if (Changed && Datasets is not null)
            {
                new PdfXfa(document).WriteDatasets(Datasets);
            }
        }
    }

    [GeneratedRegex(@"^(?<name>[^\[]*)(\[(?<index>[0-9]{1,9})\])?$")]
    private static partial Regex PartPattern();
}
