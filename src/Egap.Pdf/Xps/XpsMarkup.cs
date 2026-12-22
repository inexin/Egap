using System.Xml;
using System.Xml.Linq;

namespace Egap.Pdf.Xps;

/// <summary>
/// XML parts read safely (no DTDs [M2.71], nothing external) with markup compatibility (ECMA-376 Part 3) applied: ignorable
/// content that is not understood is removed or unwrapped, and each AlternateContent is replaced by its first choice whose
/// namespaces are understood, else its fallback.
/// </summary>
internal static class XpsMarkup
{
    private const string Compatibility = "http://schemas.openxmlformats.org/markup-compatibility/2006";

    /// <summary>The deepest nesting of elements a part may have.</summary>
    public const int MaxDepth = 256;

    /// <summary>Reads a part's XML.</summary>
    /// <param name="data">The part.</param>
    /// <param name="understood">The namespaces whose elements and attributes are kept and whose choices are taken.</param>
    /// <returns>The root element.</returns>
    /// <exception cref="XmlException">
    /// The part is not well-formed, has a DTD, nests too deeply or requires markup that is not understood.
    /// </exception>
    public static XElement Load(byte[] data, IReadOnlyCollection<string> understood)
    {
        XmlReaderSettings settings = new()
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersFromEntities = 0,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            IgnoreWhitespace = true,
        };

        // Depth first: LINQ to XML builds any depth, but walking it recursively would not survive it.
        bool compatibility = false;
        using (XmlReader check = XmlReader.Create(new MemoryStream(data, writable: false), settings))
        {
            while (check.Read())
            {
                if (check.Depth > MaxDepth)
                {
                    throw new XmlException($"The markup nests more than {MaxDepth} elements deep.");
                }

                compatibility |= check.NodeType == XmlNodeType.Element
                    && (check.NamespaceURI == Compatibility || check.GetAttribute("Ignorable", Compatibility) is not null || check.GetAttribute("MustUnderstand", Compatibility) is not null);
            }
        }

        using XmlReader reader = XmlReader.Create(new MemoryStream(data, writable: false), settings);
        XElement root;
        try
        {
            root = XDocument.Load(reader).Root!;
        }
        catch (ArgumentOutOfRangeException e)
        {
            // .NET's XML reader lets this out when a declaration's encoding cannot be switched to.
            throw new XmlException(e.Message, e);
        }

        if (compatibility)
        {
            Apply(root, understood, new HashSet<string>(StringComparer.Ordinal), []);
        }

        return root;
    }

    /// <summary>Applies markup compatibility to an element's attributes and children (ECMA-376 Part 3, 9).</summary>
    private static void Apply(XElement element, IReadOnlyCollection<string> understood, HashSet<string> ignorable, HashSet<(string Namespace, string Name)> process)
    {
        foreach (XAttribute attribute in element.Attributes().Where(a => a.Name.NamespaceName == Compatibility).ToList())
        {
            string[] tokens = attribute.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (attribute.Name.LocalName == "Ignorable")
            {
                ignorable = [.. ignorable];
                ignorable.UnionWith(tokens.Select(t => element.GetNamespaceOfPrefix(t)?.NamespaceName).Where(n => n is not null)!);
            }
            else if (attribute.Name.LocalName == "MustUnderstand")
            {
                if (tokens.Any(t => element.GetNamespaceOfPrefix(t)?.NamespaceName is not { } n || !understood.Contains(n)))
                {
                    throw new XmlException("The markup requires a namespace that is not understood.");
                }
            }
            else if (attribute.Name.LocalName == "ProcessContent")
            {
                process = [.. process];
                foreach (string token in tokens)
                {
                    if (token.Split(':', 2) is [var prefix, var name] && element.GetNamespaceOfPrefix(prefix) is { } ns)
                    {
                        process.Add((ns.NamespaceName, name));
                    }
                }
            }
        }

        foreach (XAttribute attribute in element.Attributes().Where(a => !a.IsNamespaceDeclaration).ToList())
        {
            string ns = attribute.Name.NamespaceName;
            if (ns == Compatibility || (ignorable.Contains(ns) && !understood.Contains(ns)))
            {
                attribute.Remove();
            }
        }

        foreach (XElement child in element.Elements().ToList())
        {
            string ns = child.Name.NamespaceName;
            if (child.Name == XName.Get("AlternateContent", Compatibility))
            {
                XElement? chosen = Choose(child, understood);
                if (chosen is null)
                {
                    child.Remove();
                    continue;
                }

                // The branch is processed where it stands, so its own declarations are in scope, then takes the element's place.
                Apply(chosen, understood, ignorable, process);
                List<XElement> content = [.. chosen.Elements()];
                content.ForEach(e => e.Remove());
                child.ReplaceWith(content);
            }
            else if (ignorable.Contains(ns) && !understood.Contains(ns))
            {
                if (process.Contains((ns, child.Name.LocalName)) || process.Contains((ns, "*")))
                {
                    Apply(child, understood, ignorable, process);
                    List<XElement> content = [.. child.Elements()];
                    content.ForEach(e => e.Remove());
                    child.ReplaceWith(content);
                }
                else
                {
                    child.Remove();
                }
            }
            else
            {
                Apply(child, understood, ignorable, process);
            }
        }
    }

    private static XElement? Choose(XElement alternate, IReadOnlyCollection<string> understood)
    {
        foreach (XElement branch in alternate.Elements())
        {
            if (branch.Name == XName.Get("Choice", Compatibility))
            {
                string[] required = ((string?)branch.Attribute("Requires") ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (required.Length > 0 && required.All(p => branch.GetNamespaceOfPrefix(p) is { } ns && understood.Contains(ns.NamespaceName)))
                {
                    return branch;
                }
            }
            else if (branch.Name == XName.Get("Fallback", Compatibility))
            {
                return branch;
            }
        }

        return null;
    }
}
