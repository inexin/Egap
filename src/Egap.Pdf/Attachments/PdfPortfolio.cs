using System.Globalization;
using System.Text.RegularExpressions;

using Egap.Pdf.Metadata;

namespace Egap.Pdf;

/// <summary>
/// A PDF portfolio (12.3.5): the catalog's <c>/Collection</c>, which asks viewers to show the embedded files as the document,
/// with a schema of columns, a sort order, the file opened first and, in PDF 2.0, folders. The document's own pages are the
/// cover that viewers without portfolio support show. The files themselves are <see cref="PdfDocument.Attachments"/>; a
/// file in a folder is stored under a name that starts with the folder's id in angle brackets, such as <c>&lt;3&gt;report.pdf</c>.
/// </summary>
/// <remarks>
/// A custom navigator (<c>/Navigator</c>, such as a Flash layout), colours and a split are kept as they are, but not made.
/// Member PDFs are not joined into one document.
/// </remarks>
public sealed partial class PdfPortfolio
{
    private readonly PdfDocument document;

    internal PdfPortfolio(PdfDocument document)
    {
        this.document = document;
    }

    /// <summary>The <c>/Collection</c> dictionary, or <see langword="null"/> when the document is not a portfolio.</summary>
    public PdfDictionary? Dictionary => document.Catalog.Get<PdfDictionary>("Collection");

    /// <summary>Whether the document is a portfolio: its catalog has a <c>/Collection</c>.</summary>
    public bool IsPortfolio => Dictionary is not null;

    /// <summary>
    /// How viewers lay out the files (<c>/View</c>): <see cref="PdfPortfolioView.Details"/> when missing. A custom view,
    /// drawn by a navigator, can be read but not set.
    /// </summary>
    /// <exception cref="InvalidOperationException">Set on a document that is not a portfolio.</exception>
    /// <exception cref="ArgumentException">Set to <see cref="PdfPortfolioView.Custom"/>.</exception>
    public PdfPortfolioView View
    {
        get => Dictionary?.GetName("View")?.Value switch
        {
            "T" => PdfPortfolioView.Tile,
            "H" => PdfPortfolioView.Hidden,
            "C" => PdfPortfolioView.Custom,
            _ => PdfPortfolioView.Details,
        };
        set => Required()["View"] = PdfName.Get(ViewName(value));
    }

    /// <summary>
    /// The columns viewers show for the files (<c>/Schema</c>), ordered by <see cref="PdfPortfolioField.Order"/> and then
    /// key; empty when there is no schema.
    /// </summary>
    public IReadOnlyList<PdfPortfolioField> Fields
    {
        get
        {
            if (Dictionary?.Get<PdfDictionary>("Schema") is not PdfDictionary schema)
            {
                return [];
            }

            return [.. schema.Keys.Where(k => k.Value != "Type" && schema.Get(k) is PdfDictionary)
                .Select(k => new PdfPortfolioField(k.Value, schema.Get<PdfDictionary>(k)!))
                .OrderBy(f => f.Order ?? int.MaxValue).ThenBy(f => f.Key, StringComparer.Ordinal)];
        }
    }

    /// <summary>
    /// The sort order (<c>/Sort</c>): the field keys files are sorted by, first to last, each ascending or not; empty for
    /// the viewer's own order. Setting an empty list removes it.
    /// </summary>
    /// <exception cref="InvalidOperationException">Set on a document that is not a portfolio.</exception>
    public IReadOnlyList<PdfPortfolioSortKey> Sort
    {
        get
        {
            if (Dictionary?.Get<PdfDictionary>("Sort") is not PdfDictionary sort)
            {
                return [];
            }

            List<string> keys = sort.Get("S") switch
            {
                PdfName one => [one.Value],
                PdfArray many => [.. Enumerable.Range(0, many.Count).Select(many.GetName).OfType<PdfName>().Select(n => n.Value)],
                _ => [],
            };
            PdfObject? ascending = sort.Get("A");
            return [.. keys.Select((key, i) => new PdfPortfolioSortKey(key, ascending switch
            {
                PdfBoolean flag => flag.Value,
                PdfArray { Count: > 0 } flags => flags.GetBool(Math.Min(i, flags.Count - 1)) ?? true,
                _ => true,
            }))];
        }

        set
        {
            ArgumentNullException.ThrowIfNull(value);
            PdfDictionary collection = Required();
            if (value.Count == 0)
            {
                collection.Remove("Sort");
                return;
            }

            collection["Sort"] = new PdfDictionary
            {
                ["Type"] = PdfName.Get("CollectionSort"),
                ["S"] = value.Count == 1 ? PdfName.Get(value[0].Key) : new PdfArray(value.Select(k => (PdfObject)PdfName.Get(k.Key))),
                ["A"] = value.Count == 1 ? PdfBoolean.Get(value[0].Ascending) : new PdfArray(value.Select(k => (PdfObject)PdfBoolean.Get(k.Ascending))),
            };
        }
    }

    /// <summary>
    /// The name of the file viewers open first (<c>/D</c>), as <see cref="PdfAttachment.Name"/> gives it; <see langword="null"/>
    /// for the cover. Setting <see langword="null"/> removes it.
    /// </summary>
    /// <exception cref="InvalidOperationException">Set on a document that is not a portfolio.</exception>
    /// <exception cref="ArgumentException">Set to a name the document has no attachment for.</exception>
    public string? InitialFile
    {
        get => Dictionary?.Get<PdfString>("D")?.ToText();
        set
        {
            PdfDictionary collection = Required();
            if (value is not null && !document.Attachments.TryGet(value, out _))
            {
                throw new ArgumentException($"There is no attachment '{value}'.", nameof(value));
            }

            collection["D"] = value is null ? null : PdfString.FromText(value);
        }
    }

    /// <summary>The root folder (<c>/Folders</c>, PDF 2.0), or <see langword="null"/> when the portfolio has no folders.</summary>
    public PdfPortfolioFolder? RootFolder => Dictionary?.Get<PdfDictionary>("Folders") is PdfDictionary root
        ? new PdfPortfolioFolder(root, null, document)
        : null;

    /// <summary>
    /// Makes the document a portfolio, or sets the view of one it already is. The document opens on its file list in viewers
    /// without portfolio support (<c>/PageMode /UseAttachments</c>), and asks for PDF 1.7 at least.
    /// </summary>
    /// <exception cref="ArgumentException">The view is <see cref="PdfPortfolioView.Custom"/>.</exception>
    public void Create(PdfPortfolioView view = PdfPortfolioView.Details)
    {
        string name = ViewName(view);
        // Stored only when new: one already there may be an indirect object, which cannot be stored again.
        if (Dictionary is not PdfDictionary collection)
        {
            collection = new PdfDictionary { ["Type"] = PdfName.Get("Collection") };
            document.Catalog["Collection"] = collection;
        }

        collection["View"] = PdfName.Get(name);
        document.Catalog["PageMode"] = PdfName.Get("UseAttachments");
        if (string.CompareOrdinal(document.Version, "1.7") < 0)
        {
            document.Catalog["Version"] = PdfName.Get("1.7");
        }
    }

    /// <summary>
    /// Turns the portfolio back into a plain PDF with attachments: the <c>/Collection</c> and every file's item values
    /// (<c>/CI</c>) are removed, and files in folders lose their folder prefix where no other file has that name.
    /// </summary>
    /// <returns>Whether the document was a portfolio.</returns>
    public bool Remove()
    {
        if (!IsPortfolio)
        {
            return false;
        }

        List<PdfAttachment> files = [.. document.Attachments];
        document.Catalog.Remove("Collection");
        HashSet<string> names = [.. files.Select(f => f.Name)];
        foreach (PdfAttachment file in files)
        {
            file.FileSpecification.Remove("CI");
            if (FolderPrefix().Match(file.Name) is { Success: true } prefix)
            {
                string plain = file.Name[prefix.Length..];
                if (plain.Length > 0 && names.Add(plain))
                {
                    names.Remove(file.Name);
                    document.Attachments.Rename(file.Name, plain);
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Adds a column to the schema, replacing any of the same key. Fields of the file's own properties (name, description,
    /// size, dates) show them; text, date and number fields show the values set with <see cref="SetValue(PdfAttachment, string, string?)"/>.
    /// </summary>
    /// <param name="key">The key the field is stored under, such as <c>author</c>; a PDF name.</param>
    /// <param name="label">The column heading.</param>
    /// <param name="type">What the column holds.</param>
    /// <param name="order">Where the column goes, smallest first; <see langword="null"/> to leave it to the viewer.</param>
    /// <param name="visible">Whether the column is shown.</param>
    /// <param name="editable">Whether viewers may let users edit the values.</param>
    /// <exception cref="InvalidOperationException">The document is not a portfolio.</exception>
    public PdfPortfolioField AddField(string key, string label, PdfPortfolioFieldType type, int? order = null, bool visible = true, bool editable = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(label);
        if (key == "Type")
        {
            throw new ArgumentException("A field key may not be Type.", nameof(key));
        }

        PdfDictionary collection = Required();
        if (collection.Get<PdfDictionary>("Schema") is not PdfDictionary schema)
        {
            schema = new PdfDictionary { ["Type"] = PdfName.Get("CollectionSchema") };
            collection["Schema"] = schema;
        }

        PdfDictionary field = new()
        {
            ["Type"] = PdfName.Get("CollectionField"),
            ["Subtype"] = PdfName.Get(PdfPortfolioField.SubtypeName(type)),
            ["N"] = PdfString.FromText(label),
        };
        schema[key] = field;
        PdfPortfolioField added = new(key, field) { Visible = visible, Editable = editable, Order = order };
        return added;
    }

    /// <summary>Removes a column from the schema; the files' values for it stay.</summary>
    /// <returns>Whether there was one.</returns>
    public bool RemoveField(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return key != "Type" && Dictionary?.Get<PdfDictionary>("Schema") is PdfDictionary schema && schema.Remove(key);
    }

    /// <summary>
    /// Adds a folder, under another or at the top, making the root folder (<c>/Folders</c>) when there is none. Folder names
    /// need not be unique; each folder gets a new id. Folders nest at most 256 deep below the root.
    /// </summary>
    /// <exception cref="InvalidOperationException">The document is not a portfolio, or the parent is 256 folders deep.</exception>
    public PdfPortfolioFolder AddFolder(string name, PdfPortfolioFolder? parent = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        PdfDictionary collection = Required();
        if (RootFolder is not PdfPortfolioFolder root)
        {
            PdfDictionary rootDictionary = new() { ["Type"] = PdfName.Get("Folder"), ["ID"] = new PdfInteger(0), ["Name"] = PdfString.FromText("") };
            collection["Folders"] = document.Objects.Add(rootDictionary);
            root = RootFolder!;
        }

        parent ??= root;
        if (parent.Depth >= PdfPortfolioFolder.MaxDepth)
        {
            throw new InvalidOperationException($"Folders nest at most {PdfPortfolioFolder.MaxDepth} deep.");
        }

        int id = AllFolders().Select(f => f.Id).DefaultIfEmpty(0).Max() + 1;
        PdfDictionary folder = new()
        {
            ["Type"] = PdfName.Get("Folder"),
            ["ID"] = new PdfInteger(id),
            ["Name"] = PdfString.FromText(name),
            ["Parent"] = parent.Reference,
            ["CreationDate"] = PdfString.FromText(PdfDate.FormatPdf(document.Clock.GetLocalNow())),
        };
        PdfReference reference = document.Objects.Add(folder);
        IReadOnlyList<PdfPortfolioFolder> siblings = parent.Children;
        if (siblings.Count > 0)
        {
            siblings[^1].Dictionary["Next"] = reference;
        }
        else
        {
            parent.Dictionary["Child"] = reference;
        }

        IReadOnlyList<PdfPortfolioFolder> children = parent.Children;
        return children[^1];
    }

    /// <summary>Every folder, the root first, parents before their children, to 256 folders below the root.</summary>
    public IReadOnlyList<PdfPortfolioFolder> AllFolders()
    {
        List<PdfPortfolioFolder> all = [];
        if (RootFolder is not PdfPortfolioFolder root)
        {
            return all;
        }

        // Each dictionary is listed once, however many folders name it, so what waits is never more than what is listed.
        HashSet<PdfDictionary> listed = new(ReferenceEqualityComparer.Instance) { root.Dictionary };
        Stack<PdfPortfolioFolder> pending = new([root]);
        while (pending.TryPop(out PdfPortfolioFolder? folder))
        {
            all.Add(folder);
            List<PdfPortfolioFolder> children = folder.ChildrenNotIn(listed);
            for (int i = children.Count - 1; i >= 0; i--)
            {
                pending.Push(children[i]);
            }
        }

        return all;
    }

    /// <summary>
    /// Embeds a file in the portfolio, in a folder or at the top, replacing a file of that name in that folder. Its file
    /// name is <paramref name="name"/>; its attachment name carries the folder's id. Otherwise as
    /// <see cref="PdfAttachmentCollection.Add(string, ReadOnlySpan{byte}, string?, string?, DateTimeOffset?)"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The document is not a portfolio.</exception>
    public PdfAttachment AddFile(string name, ReadOnlySpan<byte> bytes, PdfPortfolioFolder? folder = null, string? mimeType = null, string? description = null, DateTimeOffset? modified = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        Required();
        string key = folder is null || folder.Parent is null ? name : $"<{folder.Id.ToString(CultureInfo.InvariantCulture)}>{name}";
        PdfAttachment attachment = document.Attachments.Add(key, bytes, mimeType, description, modified);
        attachment.FileSpecification["F"] = PdfString.FromText(name);
        attachment.FileSpecification["UF"] = PdfString.FromText(name);
        return attachment;
    }

    /// <summary>
    /// The folder a file is in: the folder whose id starts its attachment name, else the root folder; <see langword="null"/>
    /// when the portfolio has no folders, or the id names none.
    /// </summary>
    public PdfPortfolioFolder? FolderOf(PdfAttachment attachment)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        return FolderOf(attachment, AllFolders());
    }

    private static PdfPortfolioFolder? FolderOf(PdfAttachment attachment, IReadOnlyList<PdfPortfolioFolder> folders)
    {
        if (folders.Count == 0)
        {
            return null;
        }

        return FolderPrefix().Match(attachment.Name) is { Success: true } prefix
            ? folders.FirstOrDefault(f => f.Id.ToString(CultureInfo.InvariantCulture) == prefix.Groups[1].Value)
            : folders[0];
    }

    /// <summary>The files in a folder, in attachment order.</summary>
    public IReadOnlyList<PdfAttachment> FilesIn(PdfPortfolioFolder folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        IReadOnlyList<PdfPortfolioFolder> folders = AllFolders();
        return [.. document.Attachments.Where(a => folder.Equals(FolderOf(a, folders)))];
    }

    /// <summary>
    /// A file's value for a schema field: a <see cref="string"/>, <see cref="DateTimeOffset"/> or <see cref="double"/> by the
    /// field's type. Fields of the file's own properties read them; the others read the file's item (<c>/CI</c>).
    /// <see langword="null"/> when there is none.
    /// </summary>
    public object? GetValue(PdfAttachment attachment, string key)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        ArgumentNullException.ThrowIfNull(key);
        PdfPortfolioFieldType? type = Fields.FirstOrDefault(f => f.Key == key)?.Type;
        switch (type)
        {
            case PdfPortfolioFieldType.FileName:
                return attachment.FileName;
            case PdfPortfolioFieldType.Description:
                return attachment.Description;
            case PdfPortfolioFieldType.Size:
                return attachment.Size is long size ? (double)size : null;
            case PdfPortfolioFieldType.ModificationDate:
                return attachment.ModificationDate;
            case PdfPortfolioFieldType.CreationDate:
                return attachment.CreationDate;
            case PdfPortfolioFieldType.CompressedSize:
                return attachment.Stream is PdfStream stream && stream.Dictionary.GetInt("Length") is long length ? (double)length : null;
        }

        PdfObject? value = attachment.FileSpecification.Get<PdfDictionary>("CI")?.Get(key);
        if (value is PdfDictionary subitem)
        {
            value = subitem.Get("D");
        }

        return (value, type) switch
        {
            (PdfInteger or PdfReal, _) => Objects.ObjectValues.Number(value),
            (PdfString text, PdfPortfolioFieldType.Date) => (object?)PdfDate.ParsePdf(text.ToText()) ?? text.ToText(),
            (PdfString text, PdfPortfolioFieldType.Number) => double.TryParse(text.ToText(), NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : text.ToText(),
            (PdfString text, _) => text.ToText(),
            (PdfName name, _) => name.Value,
            _ => null,
        };
    }

    /// <summary>A file's text value for a field, in its item (<c>/CI</c>); <see langword="null"/> removes it.</summary>
    public void SetValue(PdfAttachment attachment, string key, string? value)
    {
        SetItem(attachment, key, value is null ? null : PdfString.FromText(value));
    }

    /// <summary>A file's date value for a field, in its item (<c>/CI</c>).</summary>
    public void SetValue(PdfAttachment attachment, string key, DateTimeOffset value)
    {
        SetItem(attachment, key, PdfString.FromText(PdfDate.FormatPdf(value)));
    }

    /// <summary>A file's number value for a field, in its item (<c>/CI</c>).</summary>
    public void SetValue(PdfAttachment attachment, string key, double value)
    {
        SetItem(attachment, key, value == Math.Floor(value) && Math.Abs(value) < long.MaxValue ? new PdfInteger((long)value) : new PdfReal(value));
    }

    internal static string ViewName(PdfPortfolioView view)
    {
        return view switch
        {
            PdfPortfolioView.Details => "D",
            PdfPortfolioView.Tile => "T",
            PdfPortfolioView.Hidden => "H",
            PdfPortfolioView.Custom => throw new ArgumentException("A custom view needs a navigator, which Egap does not make.", nameof(view)),
            _ => throw new ArgumentOutOfRangeException(nameof(view), view, "Not a view."),
        };
    }

    private void SetItem(PdfAttachment attachment, string key, PdfObject? value)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        ArgumentException.ThrowIfNullOrEmpty(key);
        Required();
        if (key == "Type")
        {
            throw new ArgumentException("A field key may not be Type.", nameof(key));
        }

        if (attachment.FileSpecification.Get<PdfDictionary>("CI") is not PdfDictionary item)
        {
            if (value is null)
            {
                return;
            }

            item = new PdfDictionary { ["Type"] = PdfName.Get("CollectionItem") };
            attachment.FileSpecification["CI"] = item;
        }

        item[key] = value;
    }

    private PdfDictionary Required()
    {
        return Dictionary ?? throw new InvalidOperationException("The document is not a portfolio; call Create first.");
    }

    /// <summary>A folder id in angle brackets at the start of an attachment name.</summary>
    [GeneratedRegex("^<([0-9]+)>")]
    private static partial Regex FolderPrefix();
}

/// <summary>How a viewer lays out a portfolio's files (12.3.5, <c>/View</c>).</summary>
public enum PdfPortfolioView
{
    /// <summary>A list with a column per schema field (<c>/D</c>), the default.</summary>
    Details,

    /// <summary>Tiles, a small picture and some fields for each file (<c>/T</c>).</summary>
    Tile,

    /// <summary>Hidden at first; the viewer shows the initial file or the cover (<c>/H</c>).</summary>
    Hidden,

    /// <summary>Drawn by a navigator the file carries (<c>/C</c>); read only.</summary>
    Custom,
}

/// <summary>A sort key of a portfolio: the field key sorted by, and the direction.</summary>
/// <param name="Key">The schema field's key.</param>
/// <param name="Ascending">Whether smallest values come first.</param>
public readonly record struct PdfPortfolioSortKey(string Key, bool Ascending = true);
