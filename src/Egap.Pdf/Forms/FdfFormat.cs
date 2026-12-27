using System.Text;

using Egap.Pdf.IO;
using Egap.Pdf.Objects;
using Egap.Pdf.Parsing;

namespace Egap.Pdf.Forms;

/// <summary>
/// FDF (ISO 32000-2, 12.7.8): PDF syntax whose trailer's <c>/Root</c> holds an <c>/FDF</c> dictionary with the fields.
/// Read with the PDF lexer and parser; the cross-reference, optional in FDF, is rebuilt by scanning when it is missing.
/// </summary>
internal static class FdfFormat
{
    /// <summary>FDF entries that are not values and are not taken: script, page templates and other FDF files.</summary>
    private static readonly string[] Ignored = ["JavaScript", "Pages", "EmbeddedFDFs"];

    public static void Read(ReadOnlyMemory<byte> bytes, PdfFormData data)
    {
        PdfDictionary fdf = Open(bytes, data, out PdfSource source);
        using (source)
        {
            data.FileName = FileName(fdf.Get("F"));
            foreach (string key in Ignored)
            {
                if (fdf.Get(key) is PdfObject value and not PdfNull)
                {
                    data.Warn(PdfWarningCode.FormDataIgnored, key switch
                    {
                        "JavaScript" => "The FDF's JavaScript was not run.",
                        "Pages" => "The FDF's page templates were not taken.",
                        _ => "The FDF's embedded FDF files were not read.",
                    });
                }
            }

            if (fdf.GetName("Encoding") is PdfName encoding && encoding.Value != "PDFDocEncoding")
            {
                data.Warn(PdfWarningCode.FormDataIgnored, $"The FDF names the encoding {encoding.Value}; its strings were read as PDFDocEncoding or Unicode.");
            }

            if (fdf.Get<PdfArray>("Fields") is PdfArray fields)
            {
                ReadFields(fields, "", data, 0, new HashSet<PdfObject>(ReferenceEqualityComparer.Instance), new Dictionary<PdfObject, string>(ReferenceEqualityComparer.Instance),
                    new Dictionary<PdfArray, List<string>>(ReferenceEqualityComparer.Instance));
            }

            if (fdf.Get<PdfArray>("Annots") is PdfArray annots)
            {
                ReadAnnots(annots, data, CommentCopy.MaxSharedObjects + bytes.Length);
            }
        }
    }

    public static void Write(PdfFormData data, Stream stream)
    {
        PdfDictionary fdf = [];
        if (data.FileName is string file)
        {
            fdf["F"] = PdfString.FromText(file);
        }

        fdf["Fields"] = Fields(Tree.Build(data.Fields));
        PdfDictionary root = new() { ["FDF"] = fdf };
        List<PdfDictionary> objects = [root];
        if (data.Comments.Count > 0)
        {
            fdf["Annots"] = Annots(data.Comments, objects);
        }

        // The cross-reference is optional in FDF, but with it a reader need not scan, where a value that looks like an
        // object or a trailer could mislead it.
        System.Globalization.CultureInfo invariant = System.Globalization.CultureInfo.InvariantCulture;
        ByteWriter output = new(1024);
        output.Write("%FDF-1.2\n%"u8);
        output.Write([0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n']);
        int[] offsets = new int[objects.Count];
        for (int i = 0; i < objects.Count; i++)
        {
            offsets[i] = output.Length;
            output.WriteAscii(string.Create(invariant, $"{i + 1} 0 obj\n"));
            ObjectWriter.Write(objects[i], output, r => r.Resolver is null && r.ObjectNumber >= 1 && r.ObjectNumber <= objects.Count ? r : null);
            output.Write("\nendobj\n"u8);
        }

        int xref = output.Length;
        output.WriteAscii(string.Create(invariant, $"xref\n0 {objects.Count + 1}\n0000000000 65535 f\r\n"));
        foreach (int offset in offsets)
        {
            output.WriteAscii(string.Create(invariant, $"{offset:D10} 00000 n\r\n"));
        }

        output.WriteAscii(string.Create(invariant, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n"));
        stream.Write(output.WrittenSpan);
    }

    /// <summary>
    /// The comments as annotation dictionaries with <c>/Page</c>, each an object of its own so that replies (<c>/IRT</c>)
    /// and popups (<c>/Popup</c>, <c>/Parent</c>) can point at them; the objects are appended to <paramref name="objects"/>.
    /// </summary>
    private static PdfArray Annots(IList<PdfFormComment> comments, List<PdfDictionary> objects)
    {
        Dictionary<PdfFormComment, PdfReference> references = new(ReferenceEqualityComparer.Instance);
        List<(PdfFormComment Comment, PdfDictionary Dictionary)> written = [];
        PdfArray annots = [];
        Dictionary<PdfFormComment, string> names = XfdfComments.Names(comments);
        foreach (PdfFormComment comment in comments)
        {
            if (references.ContainsKey(comment) || CommentCopy.Copy(comment.Annotation.Dictionary) is not PdfMarkupAnnotation copy)
            {
                continue;
            }

            PdfDictionary dictionary = copy.Dictionary;
            if (names.TryGetValue(comment, out string? name))
            {
                dictionary["NM"] = PdfString.FromText(name);
            }

            dictionary["Page"] = new PdfInteger(comment.PageIndex);
            objects.Add(dictionary);
            PdfReference reference = new(objects.Count, 0);
            references[comment] = reference;
            written.Add((comment, dictionary));
            annots.Add(reference);
        }

        foreach ((PdfFormComment comment, PdfDictionary dictionary) in written)
        {
            // In FDF /IRT is the name of the comment replied to, as that one need not be in the same file (Table 170).
            string? parent = comment.InReplyTo is PdfFormComment target ? names.GetValueOrDefault(target) ?? target.Annotation.Name : comment.InReplyToName;
            if (parent is not null)
            {
                dictionary["IRT"] = PdfString.FromText(parent);
            }

            if (comment.PopupRectangle is PdfRectangle rectangle)
            {
                PdfDictionary popup = new()
                {
                    ["Type"] = PdfName.Get("Annot"),
                    ["Subtype"] = PdfName.Get("Popup"),
                    ["Rect"] = rectangle.Normalize().ToArray(),
                    ["Page"] = new PdfInteger(comment.PageIndex),
                    ["Parent"] = references[comment],
                };
                if (comment.PopupOpen)
                {
                    popup["Open"] = PdfBoolean.True;
                }

                objects.Add(popup);
                PdfReference popupReference = new(objects.Count, 0);
                dictionary["Popup"] = popupReference;
                annots.Add(popupReference);
            }
        }

        return annots;
    }

    /// <summary>
    /// Reads <c>/Annots</c>: markup annotations Egap carries become comments on the page their <c>/Page</c> names, popups
    /// are folded into the annotation they belong to, and <c>/IRT</c> links them to the comment they reply to.
    /// </summary>
    private static void ReadAnnots(PdfArray annots, PdfFormData data, long budget)
    {
        Dictionary<PdfDictionary, PdfFormComment> comments = new(ReferenceEqualityComparer.Instance);
        List<(PdfDictionary From, PdfFormComment To)> read = [];
        List<PdfDictionary> popups = [];
        int skipped = 0;
        int tooLarge = 0;
        for (int i = 0; i < annots.Count; i++)
        {
            if (annots.Get(i) is not PdfDictionary annotation || comments.ContainsKey(annotation))
            {
                continue;
            }

            string subtype = annotation.GetName("Subtype")?.Value ?? "";
            if (subtype == "Popup")
            {
                popups.Add(annotation);
                continue;
            }

            if (!PdfFormComment.Subtypes.Contains(subtype) || annotation.GetInt("Page") is not long page || page < 0 || page > int.MaxValue
                || PdfRectangle.FromArray(annotation.Get<PdfArray>("Rect")) is null || data.Comments.Count >= PdfFormData.MaxComments)
            {
                skipped++;
                continue;
            }

            if (CommentCopy.Copy(annotation, ref budget) is not PdfMarkupAnnotation copy)
            {
                tooLarge++;
                continue;
            }

            PdfFormComment comment = new((int)page, copy);
            comments[annotation] = comment;
            read.Add((annotation, comment));
            data.Comments.Add(comment);
        }

        // A name many comments share, or name as their parent, is turned into text once.
        Dictionary<PdfString, string> texts = new(ReferenceEqualityComparer.Instance);
        string Text(PdfString value) => texts.TryGetValue(value, out string? text) ? text : texts[value] = value.ToText();

        Dictionary<(int Page, string Name), PdfFormComment> named = [];
        foreach ((_, PdfFormComment comment) in read)
        {
            if (comment.Annotation.Dictionary.Get<PdfString>("NM") is PdfString name)
            {
                named.TryAdd((comment.PageIndex, Text(name)), comment);
            }
        }

        foreach ((PdfDictionary from, PdfFormComment to) in read)
        {
            if (from.Get<PdfString>("IRT") is PdfString id)
            {
                string name = Text(id);
                if (named.TryGetValue((to.PageIndex, name), out PdfFormComment? parent) && !ReferenceEquals(parent, to))
                {
                    to.InReplyTo = parent;
                }
                else
                {
                    to.InReplyToName = name;
                }
            }
            else if (from.Get<PdfDictionary>("IRT") is PdfDictionary target)
            {
                if (comments.TryGetValue(target, out PdfFormComment? parent))
                {
                    to.InReplyTo = parent;
                }
                else
                {
                    to.InReplyToName = target.Get<PdfString>("NM") is PdfString own ? Text(own) : null;
                }
            }

            if (from.Get<PdfDictionary>("Popup") is PdfDictionary popup)
            {
                Popup(popup, to);
            }
        }

        foreach (PdfDictionary popup in popups)
        {
            if (popup.Get<PdfDictionary>("Parent") is PdfDictionary parent && comments.TryGetValue(parent, out PdfFormComment? comment) && comment.PopupRectangle is null)
            {
                Popup(popup, comment);
            }
        }

        if (tooLarge > 0)
        {
            data.Warn(PdfWarningCode.FormDataIgnored, $"{tooLarge} of the FDF's comments were not read: they hold more data than is taken from one file.");
        }

        if (skipped > 0)
        {
            data.Warn(PdfWarningCode.FormDataIgnored, $"{skipped} of the FDF's annotations were not read: file attachments, links and others that are not comments, and any without a page or a rectangle.");
        }
    }

    private static void Popup(PdfDictionary popup, PdfFormComment comment)
    {
        if (PdfRectangle.FromArray(popup.Get<PdfArray>("Rect"))?.Normalize() is PdfRectangle rectangle && !rectangle.IsEmpty)
        {
            comment.PopupRectangle = rectangle;
            comment.PopupOpen = popup.GetBool("Open") ?? false;
        }
    }

    /// <summary>
    /// The <c>/FDF</c> dictionary of a file, read through its cross-reference or one rebuilt by scanning. The source stays
    /// open while values load from it.
    /// </summary>
    private static PdfDictionary Open(ReadOnlyMemory<byte> bytes, PdfFormData data, out PdfSource source)
    {
        source = PdfSource.FromMemory(bytes);
        try
        {
            WarningLog log = new(strict: false);
            PdfDictionary? fdf = null;
            try
            {
                fdf = FdfDictionary(source, log, rebuild: false);
            }
            catch (PdfException e) when (e is not PdfLimitException)
            {
            }

            if (fdf is null)
            {
                // FDF files often have no cross-reference at all; scanning finds the objects and the trailer.
                log = new WarningLog(strict: false);
                fdf = FdfDictionary(source, log, rebuild: true) ?? throw new PdfException("The FDF file has no /FDF dictionary in its trailer's /Root.");
            }

            // Rebuilding is how FDF without a cross-reference is read, so it is not reported.
            data.AddWarnings(log.ToArray().Where(w => w.Code != PdfWarningCode.XrefRebuilt));
            return fdf;
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    /// <summary>The <c>/FDF</c> dictionary through the file's cross-reference, or one rebuilt by scanning; null when there is none.</summary>
    private static PdfDictionary? FdfDictionary(PdfSource source, WarningLog log, bool rebuild)
    {
        PdfReadOptions options = PdfReadOptions.Default;
        ForwardingResolver references = new();
        XrefTable xref = rebuild ? XrefRebuilder.Rebuild(source, options, log, references) : new XrefReader(source, options, log, references).Read();
        PdfObjectTable objects = new(new ObjectLoader(source, xref, options, log), log);
        ((IObjectResolver)objects).Saw(references.HighestSeen);
        references.Target = objects;
        return xref.Trailer.Get<PdfDictionary>("Root")?.Get<PdfDictionary>("FDF");
    }

    private static void ReadFields(PdfArray fields, string prefix, PdfFormData data, int depth, HashSet<PdfObject> seen, Dictionary<PdfObject, string> texts, Dictionary<PdfArray, List<string>> lists)
    {
        if (depth >= PdfFormData.MaxDepth)
        {
            data.Warn(PdfWarningCode.FormDataIgnored, $"FDF fields nested deeper than {PdfFormData.MaxDepth} levels were not read.");
            return;
        }

        // A list that many fields share as their kids holds nothing new once it has been read through.
        if (seen.Contains(fields))
        {
            return;
        }

        for (int i = 0; i < fields.Count && !data.IsFull; i++)
        {
            if (fields.Get(i) is not PdfDictionary field || !seen.Add(field))
            {
                continue;
            }

            // A name's bytes are looked at before it is decoded: a long one that many fields share is decoded for none.
            string? partial = field.Get("T") is PdfString t && t.Bytes.Length > (2 * PdfFormData.MaxNameLength) + 2 ? null : field.GetText("T") ?? "";
            if (partial is null || PdfFormData.FullName(prefix, partial) is not string name)
            {
                data.WarnLongName();
                continue;
            }

            if (name.Length > 0 && Value(field, texts, lists, out bool isName) is { } values && !data.Add(new PdfFormValue(name, values) { IsName = isName }))
            {
                return;
            }

            if (field.Get<PdfArray>("Kids") is PdfArray kids)
            {
                ReadFields(kids, name, data, depth + 1, seen, texts, lists);
            }
        }

        seen.Add(fields);
    }

    /// <summary>A field's values: <c>/V</c> as a string, name, text stream or array of them, else <c>/RV</c> as plain text.</summary>
    private static List<string>? Value(PdfDictionary field, Dictionary<PdfObject, string> texts, Dictionary<PdfArray, List<string>> lists, out bool isName)
    {
        // A string or stream that several entries can name, as an indirect object, is turned into text once.
        string Cached(PdfObject? stored, PdfObject value, Func<PdfObject, string> read)
        {
            if (stored is not PdfReference)
            {
                return read(value);
            }

            if (!texts.TryGetValue(value, out string? text))
            {
                texts[value] = text = read(value);
            }

            return text;
        }

        isName = false;
        switch (field.Get("V"))
        {
            case PdfString text:
                return [Cached(field["V"], text, v => ((PdfString)v).ToText())];
            case PdfName name:
                isName = true;
                return [name.Value];
            case PdfStream stream:
                return [Cached(field["V"], stream, v => PdfTextField.Text(v)!)];
            case PdfArray array:
                // An array that many fields can name, as an indirect object, is read once.
                bool shared = field["V"] is PdfReference;
                if (shared && lists.TryGetValue(array, out List<string>? read))
                {
                    return [.. read];
                }

                List<string> values = [];
                for (int i = 0; i < array.Count; i++)
                {
                    switch (array.Get(i))
                    {
                        case PdfString item:
                            values.Add(Cached(array[i], item, v => ((PdfString)v).ToText()));
                            break;
                        case PdfName item:
                            values.Add(item.Value);
                            break;
                    }
                }

                if (shared)
                {
                    lists[array] = [.. values];
                }

                return values;
        }

        return field.Get("RV") is PdfObject rich and (PdfString or PdfStream)
            ? [Cached(field["RV"], rich, v => RichText.ToPlain(PdfTextField.Text(v)!))]
            : null;
    }

    /// <summary>A file specification's name: a string, or a dictionary's <c>/UF</c> or <c>/F</c>.</summary>
    private static string? FileName(PdfObject? specification)
    {
        return specification switch
        {
            PdfString text => text.ToText(),
            PdfDictionary dictionary => dictionary.GetText("UF") ?? dictionary.GetText("F"),
            _ => null,
        };
    }

    private static PdfArray Fields(List<Tree> nodes)
    {
        PdfArray fields = [];
        foreach (Tree node in nodes)
        {
            PdfDictionary field = new() { ["T"] = PdfString.FromText(node.Name) };
            if (node.Value is PdfFormValue value)
            {
                field["V"] = value.Values.Count == 1 ? One(value.Values[0], value.IsName) : new PdfArray(value.Values.Select(v => One(v, value.IsName)));
            }

            if (node.Kids.Count > 0)
            {
                field["Kids"] = Fields(node.Kids);
            }

            fields.Add(field);
        }

        return fields;

        static PdfObject One(string text, bool isName) => isName ? PdfName.Get(text) : PdfString.FromText(text);
    }
}

/// <summary>Fully qualified names as a tree of partial names, for the formats that nest fields.</summary>
internal sealed class Tree(string name)
{
    /// <summary>The most levels written, well inside what readers and the PDF parser follow.</summary>
    public const int MaxNesting = 32;

    public string Name { get; } = name;

    public PdfFormValue? Value { get; set; }

    public List<Tree> Kids { get; } = [];

    /// <summary>The values' names split at periods into nested nodes, in first-seen order; a later value of a name wins.</summary>
    public static List<Tree> Build(IEnumerable<PdfFormValue> values)
    {
        Tree root = new("");
        Dictionary<string, Tree> byPath = [];
        foreach (PdfFormValue value in values)
        {
            Tree node = root;
            string path = "";
            // Names nested deeper than the readers follow keep the rest in one partial name with its periods, which a reader
            // joins back to the same full name.
            foreach (string part in value.Name.Split('.', MaxNesting))
            {
                path = path.Length == 0 ? part : $"{path}.{part}";
                if (!byPath.TryGetValue(path, out Tree? next))
                {
                    next = new Tree(part);
                    byPath[path] = next;
                    node.Kids.Add(next);
                }

                node = next;
            }

            node.Value = value;
        }

        return root.Kids;
    }
}

/// <summary>Rich text (XHTML, 12.7.4.3.4) as plain text: the text of its elements, a line per paragraph.</summary>
internal static class RichText
{
    public static string ToPlain(string xhtml)
    {
        try
        {
            System.Xml.XmlReaderSettings settings = new() { DtdProcessing = System.Xml.DtdProcessing.Ignore, XmlResolver = null, ConformanceLevel = System.Xml.ConformanceLevel.Fragment };
            using System.Xml.XmlReader reader = System.Xml.XmlReader.Create(new StringReader(xhtml), settings);
            List<System.Xml.Linq.XNode> nodes = [];
            reader.MoveToContent();
            while (!reader.EOF)
            {
                if (reader.NodeType is System.Xml.XmlNodeType.Element or System.Xml.XmlNodeType.Text or System.Xml.XmlNodeType.CDATA)
                {
                    nodes.Add(System.Xml.Linq.XNode.ReadFrom(reader));
                }
                else
                {
                    reader.Read();
                }
            }

            return ToPlain(nodes);
        }
        catch (System.Xml.XmlException)
        {
            return xhtml;
        }
    }

    /// <summary>The text of nodes, with a line break between paragraphs and at each <c>br</c>.</summary>
    public static string ToPlain(IEnumerable<System.Xml.Linq.XNode> nodes)
    {
        StringBuilder text = new();
        bool any = false;
        foreach (System.Xml.Linq.XNode node in nodes.SelectMany(n => n is System.Xml.Linq.XElement e ? e.DescendantNodesAndSelf() : [n]))
        {
            switch (node)
            {
                case System.Xml.Linq.XElement { Name.LocalName: "p" or "div" } when any:
                case System.Xml.Linq.XElement { Name.LocalName: "br" }:
                    text.Append('\n');
                    break;
                case System.Xml.Linq.XText run:
                    text.Append(run.Value);
                    any = true;
                    break;
            }
        }

        return text.ToString();
    }
}
