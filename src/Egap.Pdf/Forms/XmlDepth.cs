using System.Xml.Linq;

namespace Egap.Pdf.Forms;

/// <summary>
/// How deep XML from a file may nest. LINQ to XML parses any depth, but copying an element or taking its text recurses
/// once per level, so depth is checked before a tree is used.
/// </summary>
internal static class XmlDepth
{
    public const int Max = 1000;

    /// <summary>Whether elements nest deeper than <see cref="Max"/>, the root being the first level.</summary>
    public static bool TooDeep(XElement root)
    {
        // Walked through the nodes' own links, so that a check of ordinary XML allocates nothing.
        XNode node = root;
        int depth = 1;
        while (true)
        {
            if (node is XElement element)
            {
                if (depth > Max)
                {
                    return true;
                }

                // FirstNode makes an object for an element's text, so it is asked for only where there are elements.
                if (element.HasElements)
                {
                    node = element.FirstNode!;
                    depth++;
                    continue;
                }
            }

            while (node != root && node.NextNode is null)
            {
                node = node.Parent!;
                depth--;
            }

            if (node == root)
            {
                return false;
            }

            node = node.NextNode!;
        }
    }
}
