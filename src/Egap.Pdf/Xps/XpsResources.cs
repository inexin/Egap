using System.Xml.Linq;

namespace Egap.Pdf.Xps;

/// <summary>
/// The resources in scope (ECMA-388 14.2): a dictionary and the ones around it. A definition is looked at from where it
/// stands, so it sees what was defined before it, in its dictionary and outside it, and never itself.
/// </summary>
internal sealed class XpsResources
{
    private readonly XpsResources? outer;
    private readonly Dictionary<string, (XElement Element, int Index, string Part)> entries;
    private readonly int before;

    private XpsResources(XpsResources? outer, Dictionary<string, (XElement, int, string)> entries, int before)
    {
        this.outer = outer;
        this.entries = entries;
        this.before = before;
    }

    /// <summary>No resources.</summary>
    public static XpsResources None { get; } = new(null, [], 0);

    /// <summary>A dictionary's definitions by key; where a key is repeated, the first stands.</summary>
    /// <param name="dictionary">The <c>ResourceDictionary</c> element.</param>
    /// <param name="keyName">The dialect's <c>x:Key</c>.</param>
    /// <param name="part">The part the dictionary is in, which its relative references resolve against.</param>
    public static Dictionary<string, (XElement Element, int Index, string Part)> Read(XElement dictionary, XName keyName, string part)
    {
        Dictionary<string, (XElement, int, string)> entries = new(StringComparer.Ordinal);
        int index = 0;
        foreach (XElement element in dictionary.Elements())
        {
            if ((string?)element.Attribute(keyName) is { } key && entries.TryAdd(key, (element, index, part)))
            {
                index++;
            }
        }

        return entries;
    }

    /// <summary>These resources with a dictionary's inside them.</summary>
    /// <param name="dictionary">What <see cref="Read"/> made of the dictionary; one read serves every reference to it.</param>
    public XpsResources With(Dictionary<string, (XElement Element, int Index, string Part)> dictionary) =>
        dictionary.Count == 0 ? this : new XpsResources(this, dictionary, dictionary.Count);

    /// <inheritdoc/>
    public override bool Equals(object? obj) =>
        obj is XpsResources other && ReferenceEquals(outer, other.outer) && ReferenceEquals(entries, other.entries) && before == other.before;

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(outer, entries, before);

    /// <summary>The resource a key names, with the resources its own references see; null when there is none.</summary>
    public (XElement Element, XpsResources Scope, string Part)? Find(string key)
    {
        for (XpsResources? scope = this; scope is not null; scope = scope.outer)
        {
            if (scope.entries.TryGetValue(key, out var entry) && entry.Index < scope.before)
            {
                return (entry.Element, new XpsResources(scope.outer, scope.entries, entry.Index), entry.Part);
            }
        }

        return null;
    }
}
