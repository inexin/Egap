using System.Text;
using System.Xml;

namespace Egap.Documents.XslFo;

/// <summary>An element of an XSL-FO file: a formatting object, or an element of another namespace (an SVG drawing, say).</summary>
internal sealed class FoElement(string namespaceUri, string localName, string prefix, FoElement? parent)
{
    /// <summary>The XSL formatting objects namespace (XSL 1.1, 1.2).</summary>
    public const string FoNamespace = "http://www.w3.org/1999/XSL/Format";

    /// <summary>The XML namespace, of <c>xml:lang</c> and <c>xml:space</c>.</summary>
    public const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";

    public string NamespaceUri { get; } = namespaceUri;

    public string LocalName { get; } = localName;

    public string Prefix { get; } = prefix;

    public FoElement? Parent { get; } = parent;

    /// <summary>The attributes as written: namespace, local name, prefix and value; namespace declarations left out.</summary>
    public List<(string NamespaceUri, string LocalName, string Prefix, string Value)> Attributes { get; } = [];

    /// <summary>The element's content in order: <see cref="FoElement"/>s and text strings.</summary>
    public List<object> Children { get; } = [];

    /// <summary>The line the element starts on, for warnings.</summary>
    public int Line { get; init; }

    /// <summary>Whether this is a formatting object.</summary>
    public bool IsFo => NamespaceUri == FoNamespace;

    /// <summary>Whether this is the formatting object <paramref name="name"/>.</summary>
    public bool Is(string name) => NamespaceUri == FoNamespace && LocalName == name;

    /// <summary>The value of an attribute in no namespace, or null.</summary>
    public string? Attribute(string name)
    {
        foreach ((string ns, string local, _, string value) in Attributes)
        {
            if (ns.Length == 0 && local == name)
            {
                return value;
            }
        }

        return null;
    }

    /// <summary>The value of an attribute in <paramref name="namespaceUri"/>, or null.</summary>
    public string? Attribute(string namespaceUri, string name)
    {
        foreach ((string ns, string local, _, string value) in Attributes)
        {
            if (ns == namespaceUri && local == name)
            {
                return value;
            }
        }

        return null;
    }

    /// <summary>The child elements.</summary>
    public IEnumerable<FoElement> Elements => Children.OfType<FoElement>();

    /// <summary>The child formatting objects named <paramref name="name"/>.</summary>
    public IEnumerable<FoElement> Fo(string name) => Children.OfType<FoElement>().Where(e => e.Is(name));

    /// <summary>The first child formatting object named <paramref name="name"/>, or null.</summary>
    public FoElement? FirstFo(string name) => Children.OfType<FoElement>().FirstOrDefault(e => e.Is(name));

    /// <summary>The text of the element and every element in it, in order.</summary>
    public string Text
    {
        get
        {
            StringBuilder text = new();
            Append(this, text);
            return text.ToString();

            static void Append(FoElement element, StringBuilder text)
            {
                foreach (object child in element.Children)
                {
                    if (child is string s)
                    {
                        text.Append(s);
                    }
                    else
                    {
                        Append((FoElement)child, text);
                    }
                }
            }
        }
    }

    /// <summary>The element and its content as an XML document of its own, its namespaces declared where they are used.</summary>
    public string ToXml()
    {
        StringBuilder xml = new();
        using (XmlWriter writer = XmlWriter.Create(xml, new XmlWriterSettings { OmitXmlDeclaration = true, CheckCharacters = false }))
        {
            Write(writer, this);
        }

        return xml.ToString();

        static void Write(XmlWriter writer, FoElement element)
        {
            writer.WriteStartElement(element.Prefix, element.LocalName, element.NamespaceUri);
            foreach ((string ns, string local, string prefix, string value) in element.Attributes)
            {
                writer.WriteAttributeString(prefix, local, ns.Length == 0 ? null : ns, value);
            }

            foreach (object child in element.Children)
            {
                if (child is string text)
                {
                    writer.WriteString(text);
                }
                else
                {
                    Write(writer, (FoElement)child);
                }
            }

            writer.WriteEndElement();
        }
    }

    /// <summary>The element's name as written, for warnings.</summary>
    public override string ToString() => IsFo ? "fo:" + LocalName : LocalName;
}

/// <summary>Reads an XSL-FO file into a tree of <see cref="FoElement"/>s.</summary>
internal static class FoTreeReader
{
    /// <summary>
    /// Reads the file's elements and text. Document type declarations are refused, so no entity is expanded and nothing
    /// outside the file is fetched; comments and processing instructions are left out.
    /// </summary>
    /// <exception cref="DocumentException">The file is not well-formed XML, or its root is not <c>fo:root</c>.</exception>
    /// <exception cref="DocumentLimitException">The file is larger than <see cref="DocumentLimits.MaxPartSize"/>, or nests deeper than <see cref="DocumentLimits.MaxDepth"/>.</exception>
    public static FoElement Read(byte[] bytes, DocumentLimits limits)
    {
        if (bytes.LongLength > limits.MaxPartSize)
        {
            throw new DocumentLimitException($"The file is {bytes.LongLength} bytes, more than the limit of {limits.MaxPartSize}.");
        }

        XmlReaderSettings settings = new()
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersFromEntities = 1024,
            CloseInput = true,
        };

        try
        {
            using XmlReader reader = XmlReader.Create(new MemoryStream(bytes, writable: false), settings);
            IXmlLineInfo? lines = reader as IXmlLineInfo;
            FoElement? root = null;
            FoElement? current = null;
            int depth = 0;
            int count = 0;
            StringBuilder text = new();
            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                        Flush(current, text);
                        if (++depth > limits.MaxDepth)
                        {
                            throw new DocumentLimitException($"Elements nest deeper than the limit of {limits.MaxDepth}.");
                        }

                        if ((++count & 1023) == 0)
                        {
                            limits.Cancellation.ThrowIfCancellationRequested();
                        }

                        FoElement element = new(reader.NamespaceURI, reader.LocalName, reader.Prefix, current) { Line = lines?.LineNumber ?? 0 };
                        if (root is null)
                        {
                            if (!element.Is("root"))
                            {
                                throw new DocumentException("The file is not XSL-FO: its root element is not fo:root.");
                            }

                            root = element;
                        }
                        else
                        {
                            current!.Children.Add(element);
                        }

                        bool empty = reader.IsEmptyElement;
                        if (reader.MoveToFirstAttribute())
                        {
                            do
                            {
                                if (reader.NamespaceURI != "http://www.w3.org/2000/xmlns/")
                                {
                                    element.Attributes.Add((reader.NamespaceURI, reader.LocalName, reader.Prefix, reader.Value));
                                }
                            }
                            while (reader.MoveToNextAttribute());
                            reader.MoveToElement();
                        }

                        if (empty)
                        {
                            depth--;
                        }
                        else
                        {
                            current = element;
                        }

                        break;
                    case XmlNodeType.EndElement:
                        Flush(current, text);
                        depth--;
                        current = current?.Parent;
                        break;
                    case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace:
                        if (current is not null)
                        {
                            text.Append(reader.Value);
                        }

                        break;
                }
            }

            return root ?? throw new DocumentException("The file is not XSL-FO: it has no root element.");
        }
        catch (XmlException e)
        {
            throw new DocumentException("The file is not XSL-FO: " + e.Message, e);
        }

        static void Flush(FoElement? element, StringBuilder text)
        {
            if (text.Length > 0)
            {
                element?.Children.Add(text.ToString());
                text.Clear();
            }
        }
    }

    /// <summary>
    /// Whether the start of a file looks like XSL-FO: XML whose first element is <c>root</c> in the formatting objects
    /// namespace, under any prefix.
    /// </summary>
    public static bool Sniff(ReadOnlySpan<byte> head)
    {
        // The namespace name and a root element whose local name is root; the prefix is whatever the file declares.
        if (head.IndexOf("http://www.w3.org/1999/XSL/Format"u8) < 0)
        {
            return false;
        }

        int at = 0;
        while (at < head.Length)
        {
            int open = head[at..].IndexOf((byte)'<');
            if (open < 0 || at + open + 1 >= head.Length)
            {
                return false;
            }

            at += open + 1;
            byte next = head[at];
            if (next is (byte)'?' or (byte)'!')
            {
                // A declaration, comment or processing instruction before the root element.
                continue;
            }

            int end = at;
            while (end < head.Length && head[end] is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'>' or (byte)'/'))
            {
                end++;
            }

            ReadOnlySpan<byte> name = head[at..end];
            int colon = name.IndexOf((byte)':');
            return (colon < 0 ? name : name[(colon + 1)..]).SequenceEqual("root"u8);
        }

        return false;
    }
}
