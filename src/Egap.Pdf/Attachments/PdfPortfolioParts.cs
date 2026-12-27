using Egap.Pdf.Metadata;

namespace Egap.Pdf;

/// <summary>A column of a portfolio's schema (12.3.5, collection field dictionary): a thin view over its dictionary.</summary>
public sealed class PdfPortfolioField
{
    internal PdfPortfolioField(string key, PdfDictionary dictionary)
    {
        Key = key;
        Dictionary = dictionary;
    }

    /// <summary>The key the field is stored under in the schema, and in each file's item.</summary>
    public string Key { get; }

    /// <summary>The field's dictionary.</summary>
    public PdfDictionary Dictionary { get; }

    /// <summary>The column heading (<c>/N</c>); the key when there is none.</summary>
    public string Label
    {
        get => Dictionary.GetText("N") ?? Key;
        set => Dictionary["N"] = PdfString.FromText(value ?? throw new ArgumentNullException(nameof(value)));
    }

    /// <summary>What the column holds (<c>/Subtype</c>); text when the type is missing or unknown.</summary>
    public PdfPortfolioFieldType Type => Dictionary.GetName("Subtype")?.Value switch
    {
        "D" => PdfPortfolioFieldType.Date,
        "N" => PdfPortfolioFieldType.Number,
        "F" => PdfPortfolioFieldType.FileName,
        "Desc" => PdfPortfolioFieldType.Description,
        "ModDate" => PdfPortfolioFieldType.ModificationDate,
        "CreationDate" => PdfPortfolioFieldType.CreationDate,
        "Size" => PdfPortfolioFieldType.Size,
        "CompressedSize" => PdfPortfolioFieldType.CompressedSize,
        _ => PdfPortfolioFieldType.Text,
    };

    /// <summary>Where the column goes, smallest first (<c>/O</c>); <see langword="null"/> when the viewer decides.</summary>
    public int? Order
    {
        get => Dictionary.GetInt("O") is long order and >= int.MinValue and <= int.MaxValue ? (int)order : null;
        set => Dictionary["O"] = value is int order ? new PdfInteger(order) : null;
    }

    /// <summary>Whether the column is shown (<c>/V</c>); true when missing.</summary>
    public bool Visible
    {
        get => Dictionary.GetBool("V") ?? true;
        set => Dictionary["V"] = value ? null : PdfBoolean.False;
    }

    /// <summary>Whether viewers may let users edit the values (<c>/E</c>); false when missing.</summary>
    public bool Editable
    {
        get => Dictionary.GetBool("E") ?? false;
        set => Dictionary["E"] = value ? PdfBoolean.True : null;
    }

    /// <summary>The key, label and type, for debugging.</summary>
    public override string ToString()
    {
        return $"{Key} ({Label}, {Type})";
    }

    internal static string SubtypeName(PdfPortfolioFieldType type)
    {
        return type switch
        {
            PdfPortfolioFieldType.Text => "S",
            PdfPortfolioFieldType.Date => "D",
            PdfPortfolioFieldType.Number => "N",
            PdfPortfolioFieldType.FileName => "F",
            PdfPortfolioFieldType.Description => "Desc",
            PdfPortfolioFieldType.ModificationDate => "ModDate",
            PdfPortfolioFieldType.CreationDate => "CreationDate",
            PdfPortfolioFieldType.Size => "Size",
            PdfPortfolioFieldType.CompressedSize => "CompressedSize",
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Not a field type."),
        };
    }
}

/// <summary>What a portfolio column holds (12.3.5, a collection field's <c>/Subtype</c>).</summary>
public enum PdfPortfolioFieldType
{
    /// <summary>Text set for each file (<c>/S</c>).</summary>
    Text,

    /// <summary>A date set for each file (<c>/D</c>).</summary>
    Date,

    /// <summary>A number set for each file (<c>/N</c>).</summary>
    Number,

    /// <summary>The file's name (<c>/F</c>).</summary>
    FileName,

    /// <summary>The file's description (<c>/Desc</c>).</summary>
    Description,

    /// <summary>When the file was last changed (<c>/ModDate</c>).</summary>
    ModificationDate,

    /// <summary>When the file was made (<c>/CreationDate</c>).</summary>
    CreationDate,

    /// <summary>The file's size in bytes (<c>/Size</c>).</summary>
    Size,

    /// <summary>The size of the file as stored, compressed (<c>/CompressedSize</c>).</summary>
    CompressedSize,
}

/// <summary>
/// A folder of a portfolio (12.3.5.2, PDF 2.0 folder dictionary): a thin view over its dictionary. Folders form a tree
/// through <c>/Child</c> (the first child) and <c>/Next</c> (the next sibling). Two views are equal when they wrap the
/// same dictionary.
/// </summary>
public sealed class PdfPortfolioFolder : IEquatable<PdfPortfolioFolder>
{
    /// <summary>The most folders read, against loops and files built to exhaust memory.</summary>
    internal const int MaxFolders = 100_000;

    /// <summary>The most folders below the root, since each holds its chain of parents.</summary>
    internal const int MaxDepth = 256;

    private readonly PdfDocument document;

    internal PdfPortfolioFolder(PdfDictionary dictionary, PdfPortfolioFolder? parent, PdfDocument document)
    {
        Dictionary = dictionary;
        Parent = parent;
        this.document = document;
        Depth = parent is null ? 0 : parent.Depth + 1;
    }

    /// <summary>How many folders are above this one.</summary>
    internal int Depth { get; }

    /// <summary>The folder's dictionary.</summary>
    public PdfDictionary Dictionary { get; }

    /// <summary>The folder above this one, or <see langword="null"/> for the root folder.</summary>
    public PdfPortfolioFolder? Parent { get; }

    /// <summary>The folder's id (<c>/ID</c>), which starts the attachment names of the files in it.</summary>
    public int Id => Dictionary.GetInt("ID") is long id and >= 0 and <= int.MaxValue ? (int)id : -1;

    /// <summary>The folder's name (<c>/Name</c>); empty when it has none, as the root folder often does.</summary>
    public string Name
    {
        get => Dictionary.GetText("Name") ?? "";
        set => Dictionary["Name"] = PdfString.FromText(value ?? throw new ArgumentNullException(nameof(value)));
    }

    /// <summary>The folder's path from the root, names joined with slashes, such as <c>Reports/2026</c>; empty for the root.</summary>
    public string Path
    {
        get
        {
            List<string> names = [];
            for (PdfPortfolioFolder? folder = this; folder?.Parent is not null; folder = folder.Parent)
            {
                names.Add(folder.Name);
            }

            names.Reverse();
            return string.Join('/', names);
        }
    }

    /// <summary>The folder's description (<c>/Desc</c>).</summary>
    public string? Description
    {
        get => Dictionary.GetText("Desc");
        set => Dictionary["Desc"] = value is null ? null : PdfString.FromText(value);
    }

    /// <summary>When the folder was made (<c>/CreationDate</c>).</summary>
    public DateTimeOffset? CreationDate => PdfDate.ParsePdf(Dictionary.GetText("CreationDate"));

    /// <summary>When the folder was last changed (<c>/ModDate</c>).</summary>
    public DateTimeOffset? ModificationDate => PdfDate.ParsePdf(Dictionary.GetText("ModDate"));

    /// <summary>The folders directly in this one, in <c>/Child</c> and <c>/Next</c> order; a loop ends the list.</summary>
    public IReadOnlyList<PdfPortfolioFolder> Children
    {
        get
        {
            List<PdfPortfolioFolder> children = [];
            if (Depth >= MaxDepth)
            {
                return children;
            }

            // This folder and those above it, against loops, and then its children.
            HashSet<PdfDictionary> seen = new(ReferenceEqualityComparer.Instance);
            for (PdfPortfolioFolder? above = this; above is not null; above = above.Parent)
            {
                seen.Add(above.Dictionary);
            }

            for (PdfDictionary? child = Dictionary.Get<PdfDictionary>("Child"); child is not null && children.Count < MaxFolders; child = child.Get<PdfDictionary>("Next"))
            {
                if (!seen.Add(child))
                {
                    break;
                }

                children.Add(new PdfPortfolioFolder(child, this, document));
            }

            return children;
        }
    }

    /// <summary>
    /// The folders directly in this one that are not yet in <paramref name="listed"/>, which they join; the list ends at the
    /// first that is, since its following siblings joined with it, or when <paramref name="listed"/> holds the most folders read.
    /// </summary>
    internal List<PdfPortfolioFolder> ChildrenNotIn(HashSet<PdfDictionary> listed)
    {
        List<PdfPortfolioFolder> children = [];
        if (Depth >= MaxDepth)
        {
            return children;
        }

        for (PdfDictionary? child = Dictionary.Get<PdfDictionary>("Child"); child is not null && listed.Count < MaxFolders && listed.Add(child); child = child.Get<PdfDictionary>("Next"))
        {
            children.Add(new PdfPortfolioFolder(child, this, document));
        }

        return children;
    }

    /// <summary>The reference to the folder's dictionary, when it is an indirect object.</summary>
    internal PdfReference? Reference
    {
        get
        {
            PdfObject? link = Parent is null
                ? document.Catalog.Get<PdfDictionary>("Collection")?["Folders"]
                : FindLink(Parent);
            return link as PdfReference;
        }
    }

    /// <summary>Whether both views wrap the same folder dictionary.</summary>
    public bool Equals(PdfPortfolioFolder? other)
    {
        return other is not null && ReferenceEquals(Dictionary, other.Dictionary);
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj)
    {
        return Equals(obj as PdfPortfolioFolder);
    }

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Dictionary);
    }

    /// <summary>The path and id, for debugging.</summary>
    public override string ToString()
    {
        return $"/{Path} ({Id})";
    }

    /// <summary>The entry, a parent's <c>/Child</c> or a sibling's <c>/Next</c>, that points at this folder.</summary>
    private PdfObject? FindLink(PdfPortfolioFolder parent)
    {
        PdfObject? link = parent.Dictionary["Child"];
        HashSet<PdfDictionary> seen = new(ReferenceEqualityComparer.Instance);
        while (link?.Resolve() is PdfDictionary at && seen.Add(at))
        {
            if (ReferenceEquals(at, Dictionary))
            {
                return link;
            }

            link = at["Next"];
        }

        return null;
    }
}
