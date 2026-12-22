namespace Egap.Pdf.Xps;

/// <summary>
/// The names that differ between the two dialects: Microsoft XPS 1.0 (<c>.xps</c>) and OpenXPS (ECMA-388, <c>.oxps</c>).
/// The package's StartPart relationship says which one a document is (ECMA-388 D.3).
/// </summary>
internal sealed class XpsDialect
{
    private XpsDialect(string root)
    {
        Markup = root;
        ResourceKey = root + "/resourcedictionary-key";
        StartPart = root + "/fixedrepresentation";
    }

    /// <summary>Microsoft XML Paper Specification 1.0 (appendix I).</summary>
    public static XpsDialect Microsoft { get; } = new("http://schemas.microsoft.com/xps/2005/06");

    /// <summary>OpenXPS (ECMA-388, D).</summary>
    public static XpsDialect OpenXps { get; } = new("http://schemas.openxps.org/oxps/v1.0");

    /// <summary>The namespace of fixed document sequences, documents, pages and resource dictionaries.</summary>
    public string Markup { get; }

    /// <summary>The namespace of <c>x:Key</c>.</summary>
    public string ResourceKey { get; }

    /// <summary>The type of the package's relationship to the fixed document sequence.</summary>
    public string StartPart { get; }

    /// <summary>The namespaces a page's markup is understood in.</summary>
    public IReadOnlyCollection<string> Understood => [Markup, ResourceKey, "http://www.w3.org/XML/1998/namespace"];
}
