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
        Stack<(XElement Element, int Depth)> pending = new([(root, 1)]);
        while (pending.TryPop(out (XElement Element, int Depth) next))
        {
            if (next.Depth > Max)
            {
                return true;
            }

            foreach (XElement child in next.Element.Elements())
            {
                pending.Push((child, next.Depth + 1));
            }
        }

        return false;
    }
}
