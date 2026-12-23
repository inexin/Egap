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
        XElement root;
        try
        {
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
        Demand(element, understood);
        Declare(element, ref ignorable, ref process);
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
                // Its own attributes hold for the branch chosen.
                Demand(child, understood);
                (HashSet<string> within, HashSet<(string, string)> processed) = (ignorable, process);
                Declare(child, ref within, ref processed);
                XElement? chosen = Choose(child, understood);
                if (chosen is null)
                {
                    child.Remove();
                    continue;
                }

                // The branch is processed where it stands, so its own declarations are in scope, then takes the element's place.
                Apply(chosen, understood, within, processed);
                List<XElement> content = [.. chosen.Elements().Where(e => !within.Contains(e.Name.NamespaceName) || understood.Contains(e.Name.NamespaceName))];
                content.ForEach(e => e.Remove());
                child.ReplaceWith(content);
                continue;
            }

            // An element may declare itself ignorable.
            (HashSet<string> own, HashSet<(string, string)> unwrapped) = (ignorable, process);
            Declare(child, ref own, ref unwrapped);
            if (own.Contains(ns) && !understood.Contains(ns))
            {
                if (unwrapped.Contains((ns, child.Name.LocalName)) || unwrapped.Contains((ns, "*")))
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

    /// <summary>Fails when an element requires a namespace that is not understood.</summary>
    private static void Demand(XElement element, IReadOnlyCollection<string> understood)
    {
        if (element.Attribute(XName.Get("MustUnderstand", Compatibility)) is { } demanded
            && demanded.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Any(t => element.GetNamespaceOfPrefix(t)?.NamespaceName is not { } n || !understood.Contains(n)))
        {
            throw new XmlException("The markup requires a namespace that is not understood.");
        }
    }

    /// <summary>Adds what an element declares ignorable, and what of it keeps its content, to what holds around it.</summary>
    private static void Declare(XElement element, ref HashSet<string> ignorable, ref HashSet<(string Namespace, string Name)> process)
    {
        if (element.Attribute(XName.Get("Ignorable", Compatibility)) is { } ignored)
        {
            ignorable = [.. ignorable];
            ignorable.UnionWith(ignored.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(t => element.GetNamespaceOfPrefix(t)?.NamespaceName).Where(n => n is not null)!);
        }

        if (element.Attribute(XName.Get("ProcessContent", Compatibility)) is { } content)
        {
            process = [.. process];
            foreach (string token in content.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                if (token.Split(':', 2) is [var prefix, var name] && element.GetNamespaceOfPrefix(prefix) is { } ns)
                {
                    process.Add((ns.NamespaceName, name));
                }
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
