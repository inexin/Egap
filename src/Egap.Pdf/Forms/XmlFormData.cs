using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Egap.Pdf.Forms;

/// <summary>
/// XFDF (ISO 19444-1) and Acrobat's XML form data. XFDF lists <c>&lt;field name&gt;</c> elements with <c>&lt;value&gt;</c>
/// children, nested as the fields are; the XML form data is one element per field, named after it, with names that are not
/// XML names encoded and the original in an <c>xfdf:original</c> attribute. Elements are matched by local name, so files
/// that leave out or change the namespace still read.
/// </summary>
internal static class XmlFormData
{
    public static readonly XNamespace Xfdf = "http://ns.adobe.com/xfdf/";
    public static readonly XNamespace Transition = "http://ns.adobe.com/xfdf-transition/";

    /// <summary>The local name of the root element, or <see langword="null"/> when the bytes do not start as XML.</summary>
    public static string? RootName(ReadOnlySpan<byte> bytes)
    {
        ReadOnlySpan<byte> head = bytes[..Math.Min(bytes.Length, 4096)];
        string text = Decode(head);
        int at = 0;
        while (at < text.Length && (char.IsWhiteSpace(text[at]) || text[at] == '﻿'))
        {
            at++;
        }

        if (at >= text.Length || text[at] != '<')
        {
            return null;
        }

        // Skip the declaration, comments, processing instructions and a document type to the first element.
        while (at < text.Length)
        {
            int open = text.IndexOf('<', at);
            if (open < 0 || open + 1 >= text.Length)
            {
                return "";
            }

            char next = text[open + 1];
            if (next is '?' or '!')
            {
                int end = string.CompareOrdinal(text, open, "<!--", 0, 4) == 0 ? text.IndexOf("-->", open, StringComparison.Ordinal) : text.IndexOf('>', open);
                if (end < 0)
                {
                    return "";
                }

                at = end + 1;
                continue;
            }

            int stop = open + 1;
            while (stop < text.Length && !char.IsWhiteSpace(text[stop]) && text[stop] is not ('>' or '/'))
            {
                stop++;
            }

            string name = text[(open + 1)..stop];
            int colon = name.IndexOf(':', StringComparison.Ordinal);
            return colon >= 0 ? name[(colon + 1)..] : name;
        }

        return "";
    }

    public static void ReadXfdf(ReadOnlyMemory<byte> bytes, PdfFormData data)
    {
        XElement root = Load(bytes);
        foreach (XElement element in root.Elements())
        {
            switch (element.Name.LocalName)
            {
                case "f" when element.Attribute("href") is XAttribute href:
                    data.FileName = href.Value;
                    break;
                case "fields":
                    ReadXfdfFields(element, "", data, 0);
                    break;
                case "annots":
                    XfdfComments.Read(element, data);
                    break;
            }
        }
    }

    public static void ReadXml(ReadOnlyMemory<byte> bytes, PdfFormData data)
    {
        ReadXmlFields(Load(bytes), "", data, 0);
    }

    public static void WriteXfdf(PdfFormData data, Stream stream)
    {
        XElement root = new(Xfdf + "xfdf", new XAttribute(XNamespace.Xml + "space", "preserve"));
        if (data.FileName is string file)
        {
            root.Add(new XElement(Xfdf + "f", new XAttribute("href", Clean(file))));
        }

        root.Add(new XElement(Xfdf + "fields", XfdfFields(Tree.Build(data.Fields))));
        if (data.Comments.Count > 0)
        {
            root.Add(XfdfComments.Write(data.Comments, Xfdf));
        }

        Save(root, stream);
    }

    public static void WriteXml(PdfFormData data, Stream stream)
    {
        XElement root = new("fields", new XAttribute(XNamespace.Xmlns + "xfdf", Transition.NamespaceName), XmlFields(Tree.Build(data.Fields)));
        Save(root, stream);
    }

    /// <summary>Parses XML without document types or external entities.</summary>
    private static XElement Load(ReadOnlyMemory<byte> bytes)
    {
        XmlReaderSettings settings = new() { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, IgnoreProcessingInstructions = true, IgnoreComments = true };
        try
        {
            using MemoryStream input = new(bytes.ToArray(), writable: false);
            using XmlReader reader = XmlReader.Create(input, settings);
            XElement root = XDocument.Load(reader, LoadOptions.PreserveWhitespace).Root ?? throw new PdfException("The form data has no root element.");
            return XmlDepth.TooDeep(root) ? throw new PdfException($"The form data's XML is nested deeper than {XmlDepth.Max} elements.") : root;
        }
        catch (XmlException e)
        {
            throw new PdfException($"The form data is not well-formed XML: {e.Message}");
        }
    }

    private static void ReadXfdfFields(XElement parent, string prefix, PdfFormData data, int depth)
    {
        if (depth >= PdfFormData.MaxDepth)
        {
            data.Warn(PdfWarningCode.FormDataIgnored, $"XFDF fields nested deeper than {PdfFormData.MaxDepth} levels were not read.");
            return;
        }

        foreach (XElement field in parent.Elements().Where(e => e.Name.LocalName == "field"))
        {
            if (data.IsFull)
            {
                return;
            }

            if (PdfFormData.FullName(prefix, field.Attribute("name")?.Value ?? "") is not string name)
            {
                data.WarnLongName();
                continue;
            }

            List<string> values = [];
            bool hasValue = false;
            foreach (XElement value in field.Elements())
            {
                switch (value.Name.LocalName)
                {
                    case "value":
                        values.Add(value.Value);
                        hasValue = true;
                        break;
                    case "value-richtext":
                        values.Add(RichText.ToPlain(value.Nodes()));
                        hasValue = true;
                        break;
                }
            }

            if (hasValue && name.Length > 0 && !data.Add(new PdfFormValue(name, values)))
            {
                return;
            }

            ReadXfdfFields(field, name, data, depth + 1);
        }
    }

    private static void ReadXmlFields(XElement parent, string prefix, PdfFormData data, int depth)
    {
        if (depth >= PdfFormData.MaxDepth)
        {
            data.Warn(PdfWarningCode.FormDataIgnored, $"XML fields nested deeper than {PdfFormData.MaxDepth} levels were not read.");
            return;
        }

        // Leaf elements of the same name in a row are one field's values, as a list box with several selected writes them;
        // the run is gathered and added once it ends, each value counting towards the limit.
        string? runName = null;
        List<string> run = [];
        foreach (XElement element in parent.Elements())
        {
            if (data.IsFull)
            {
                return;
            }

            string partial = element.Attribute(Transition + "original")?.Value ?? XmlConvert.DecodeName(element.Name.LocalName);
            string? name = PdfFormData.FullName(prefix, partial);
            if (name is null)
            {
                data.WarnLongName();
                continue;
            }

            // An empty partial name below a field keeps its period here, unlike in FDF and XFDF.
            name = prefix.Length > 0 && partial.Length == 0 ? $"{prefix}." : name;
            if (!element.HasElements && runName == name)
            {
                run.Add(element.Value);
                continue;
            }

            if (!AddRun(data, runName, run))
            {
                return;
            }

            runName = null;
            run = [];
            if (element.HasElements)
            {
                ReadXmlFields(element, name, data, depth + 1);
                continue;
            }

            runName = name;
            run.Add(element.Value);
        }

        AddRun(data, runName, run);
    }

    /// <summary>Adds a run of values for one name, unless there is none; false, with a warning, when there are too many.</summary>
    private static bool AddRun(PdfFormData data, string? name, List<string> values)
    {
        return name is null || data.Add(new PdfFormValue(name, values));
    }

    private static IEnumerable<XElement> XfdfFields(List<Tree> nodes)
    {
        foreach (Tree node in nodes)
        {
            XElement field = new(Xfdf + "field", new XAttribute("name", Clean(node.Name)));
            if (node.Value is PdfFormValue value)
            {
                field.Add(value.Values.Select(v => new XElement(Xfdf + "value", Clean(v))));
            }

            field.Add(XfdfFields(node.Kids));
            yield return field;
        }
    }

    private static IEnumerable<XElement> XmlFields(List<Tree> nodes)
    {
        foreach (Tree node in nodes)
        {
            string local = XmlConvert.EncodeLocalName(node.Name.Length == 0 ? "_" : node.Name)!;
            XAttribute? original = local == node.Name ? null : new XAttribute(Transition + "original", Clean(node.Name));
            if (node.Kids.Count > 0)
            {
                // A field with both a value and kids cannot be one element; its own value is left out.
                yield return new XElement(local, original, XmlFields(node.Kids));
                continue;
            }

            IReadOnlyList<string> values = node.Value is PdfFormValue { Values.Count: > 0 } value ? value.Values : [""];
            foreach (string text in values)
            {
                yield return new XElement(local, original, Clean(text));
            }
        }
    }

    /// <summary>Text with the characters XML 1.0 cannot hold left out.</summary>
    internal static string Clean(string text)
    {
        if (!text.Any(c => !XmlConvert.IsXmlChar(c) && !char.IsSurrogate(c)))
        {
            return text;
        }

        StringBuilder kept = new(text.Length);
        foreach (char c in text)
        {
            if (XmlConvert.IsXmlChar(c) || char.IsSurrogate(c))
            {
                kept.Append(c);
            }
        }

        return kept.ToString();
    }

    private static void Save(XElement root, Stream stream)
    {
        XmlWriterSettings settings = new() { Encoding = new UTF8Encoding(false), Indent = true, NewLineChars = "\n" };
        using XmlWriter writer = XmlWriter.Create(stream, settings);
        new XDocument(new XDeclaration("1.0", "UTF-8", null), root).Save(writer);
    }

    /// <summary>The start of a file as text: UTF-16 when it starts with that byte order mark or a zero byte, else UTF-8.</summary>
    private static string Decode(ReadOnlySpan<byte> head)
    {
        if (head is [0xFF, 0xFE, ..] || head is [(byte)'<', 0, ..])
        {
            return Encoding.Unicode.GetString(head);
        }

        if (head is [0xFE, 0xFF, ..] || head is [0, (byte)'<', ..])
        {
            return Encoding.BigEndianUnicode.GetString(head);
        }

        return Encoding.UTF8.GetString(head);
    }
}
