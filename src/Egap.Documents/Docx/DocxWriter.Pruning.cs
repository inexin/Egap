using System.Xml.Linq;

namespace Egap.Documents.Docx;

/// <summary>
/// A loaded file is written from a copy of its parts. What the document no longer shows (a removed picture, chart or embedded
/// object) goes with its relationship, so the saved file does not keep it.
/// </summary>
internal sealed partial class DocxWriter
{
    // Parts that may have no relationship left to them.
    private List<string>? prunable;

    /// <summary>Removes the content relationships of a part written anew that nothing in it names.</summary>
    private void DropUnreferenced(string source, XElement root)
    {
        if (data is null)
        {
            return;
        }

        Dictionary<string, OpcRelationship>? unused = null;
        foreach (OpcRelationship relationship in package.RelationshipsOf(source))
        {
            if (IsContent(relationship.Type))
            {
                (unused ??= new(StringComparer.Ordinal))[relationship.Id] = relationship;
            }
        }

        if (unused is null)
        {
            return;
        }

        foreach (XElement element in root.DescendantsAndSelf())
        {
            for (XAttribute? attribute = element.FirstAttribute; attribute is not null; attribute = attribute.NextAttribute)
            {
                // Most attributes are WordprocessingML's own, which never name a relationship.
                if ((object)attribute.Name.Namespace != Ns.W)
                {
                    unused.Remove(attribute.Value);
                }
            }

            if (unused.Count == 0)
            {
                return;
            }
        }

        bool diagramGone = false;
        foreach (OpcRelationship relationship in unused.Values)
        {
            diagramGone |= TypeIs(relationship.Type, "diagramData");
            Note(source, relationship);
        }

        package.RemoveRelationships(source, r => unused.ContainsKey(r.Id));
        if (diagramGone)
        {
            DropDiagramDrawings(source);
        }
    }

    /// <summary>A diagram's cached drawing is named by its data part: it goes when no data part left names it.</summary>
    private void DropDiagramDrawings(string source)
    {
        HashSet<string> named = new(StringComparer.Ordinal);
        foreach (OpcRelationship relationship in package.RelationshipsOf(source))
        {
            if (!relationship.External && TypeIs(relationship.Type, "diagramData")
                && data!.Package.GetPart(OpcPackage.ResolveTarget(source, relationship.Target)) is { } part)
            {
                foreach (XAttribute attribute in part.LoadXml().Descendants().Attributes("relId"))
                {
                    named.Add(attribute.Value);
                }
            }
        }

        foreach (OpcRelationship relationship in package.RelationshipsOf(source))
        {
            if (TypeIs(relationship.Type, "diagramDrawing") && !named.Contains(relationship.Id))
            {
                Note(source, relationship);
            }
        }

        package.RemoveRelationships(source, r => TypeIs(r.Type, "diagramDrawing") && !named.Contains(r.Id));
    }

    /// <summary>Removes a part, and remembers what it referred to.</summary>
    private void RemoveWithTargets(string name)
    {
        foreach (OpcRelationship relationship in package.RelationshipsOf(name))
        {
            Note(name, relationship);
        }

        package.RemovePart(name);
    }

    private void Note(string source, OpcRelationship relationship)
    {
        if (!relationship.External)
        {
            (prunable ??= []).Add(OpcPackage.ResolveTarget(source, relationship.Target));
        }
    }

    /// <summary>Removes the parts that lost their last relationship, and then those only they referred to.</summary>
    private void Prune()
    {
        if (prunable is null)
        {
            return;
        }

        Dictionary<string, int> incoming = new(StringComparer.OrdinalIgnoreCase);
        foreach ((string source, IReadOnlyList<OpcRelationship> relationships) in package.Sources())
        {
            foreach (OpcRelationship relationship in relationships)
            {
                if (!relationship.External)
                {
                    string target = OpcPackage.ResolveTarget(source, relationship.Target);
                    incoming[target] = incoming.GetValueOrDefault(target) + 1;
                }
            }
        }

        for (int i = 0; i < prunable.Count; i++)
        {
            string name = prunable[i];
            if (incoming.GetValueOrDefault(name) > 0 || !package.HasPart(name))
            {
                continue;
            }

            foreach (OpcRelationship relationship in package.RelationshipsOf(name))
            {
                if (!relationship.External)
                {
                    string target = OpcPackage.ResolveTarget(name, relationship.Target);
                    incoming[target] = incoming.GetValueOrDefault(target) - 1;
                    prunable.Add(target);
                }
            }

            package.RemovePart(name);
        }
    }

    private static bool IsContent(string type)
    {
        return type == Ns.EgapPdfRelationship || type.AsSpan(type.LastIndexOf('/') + 1) is "image" or "hyperlink" or "chart" or "chartEx" or "oleObject"
            or "package" or "video" or "audio" or "media" or "aFChunk" or "diagramData" or "diagramLayout" or "diagramQuickStyle" or "diagramColors"
            or "control" or "hdphoto";
    }

    private static bool TypeIs(string type, string name)
    {
        return type.AsSpan(type.LastIndexOf('/') + 1).SequenceEqual(name);
    }
}
