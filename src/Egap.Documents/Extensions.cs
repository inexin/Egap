namespace Egap.Documents;

/// <summary>
/// What a format's reader found on a node that the model does not name, kept so the same format's writer can put it back
/// (Phase 6 design Q7): for DOCX, unknown elements and attributes as raw XML with their place among the mapped children.
/// Each format keeps its own data under its name ("docx", "html"); writers of other formats leave it alone. An edit that
/// removes a node removes its data with it.
/// </summary>
public sealed class ExtensionData
{
    // Nearly every node with data has one format's, so the first is kept in fields and a dictionary is made only for more.
    private string? firstFormat;
    private object? firstData;
    private Dictionary<string, object>? more;

    internal ExtensionData()
    {
    }

    /// <summary>The formats that have kept something here.</summary>
    public IReadOnlyCollection<string> Formats
    {
        get
        {
            List<string> formats = [];
            if (firstFormat is not null)
            {
                formats.Add(firstFormat);
            }

            if (more is not null)
            {
                formats.AddRange(more.Keys);
            }

            return formats;
        }
    }

    /// <summary>Whether nothing is kept.</summary>
    public bool IsEmpty => firstFormat is null && more is not { Count: > 0 };

    /// <summary>Drops what <paramref name="format"/> kept, so its writer writes only what the model says.</summary>
    /// <returns>False when the format had kept nothing.</returns>
    public bool Remove(string format)
    {
        if (firstFormat == format)
        {
            firstFormat = null;
            firstData = null;
            return true;
        }

        return more is not null && more.Remove(format);
    }

    /// <summary>Drops everything kept.</summary>
    public void Clear()
    {
        firstFormat = null;
        firstData = null;
        more = null;
    }

    /// <summary>The data <paramref name="format"/> kept, of the type its reader uses, or null.</summary>
    internal T? Get<T>(string format)
        where T : class
    {
        return firstFormat == format ? firstData as T : more?.GetValueOrDefault(format) as T;
    }

    /// <summary>Keeps <paramref name="data"/> for <paramref name="format"/>; it must not change once kept, as copies share it.</summary>
    internal void Set(string format, object? data)
    {
        if (data is null)
        {
            Remove(format);
        }
        else if (firstFormat is null || firstFormat == format)
        {
            more?.Remove(format);
            firstFormat = format;
            firstData = data;
        }
        else
        {
            (more ??= new Dictionary<string, object>(StringComparer.Ordinal))[format] = data;
        }
    }

    internal ExtensionData Copy()
    {
        return new ExtensionData
        {
            firstFormat = firstFormat,
            firstData = firstData,
            more = more is null ? null : new Dictionary<string, object>(more, StringComparer.Ordinal),
        };
    }
}

/// <summary>What a tracked change did (Phase 6 design Q8: changes are marks on the nodes they change).</summary>
public enum RevisionKind
{
    /// <summary>Inserted.</summary>
    Insertion,

    /// <summary>Deleted; the content stays until the change is accepted.</summary>
    Deletion,

    /// <summary>Moved away from here; like a deletion.</summary>
    MoveFrom,

    /// <summary>Moved to here; like an insertion.</summary>
    MoveTo,
}

/// <summary>A tracked insertion, deletion or move on a node: what, who and when.</summary>
/// <param name="Kind">What the change did.</param>
/// <param name="Author">Who made it.</param>
/// <param name="Date">When, if known.</param>
public sealed record Revision(RevisionKind Kind, string Author, DateTimeOffset? Date = null)
{
    // The move's name, or a Nested with it and the change under a deletion: one field, so that an ordinary change is no larger.
    private readonly object? detail;

    /// <summary>Whether the change removes the content (a deletion or the source of a move).</summary>
    public bool Removes => Kind is RevisionKind.Deletion or RevisionKind.MoveFrom;

    /// <summary>
    /// For a move, the name its source (<see cref="RevisionKind.MoveFrom"/>) and destination (<see cref="RevisionKind.MoveTo"/>)
    /// share, so a word processor shows them as one move; null when unknown. DOCX keeps it in the move's range markup
    /// (<c>w:moveFromRangeStart</c> and <c>w:moveToRangeStart</c>).
    /// </summary>
    public string? MoveName
    {
        get => detail is Nested nested ? nested.MoveName : (string?)detail;
        init => detail = Insertion is { } insertion ? new Nested(value, insertion) : value;
    }

    /// <summary>
    /// For a deletion of content that was itself inserted (or moved there) as a tracked change: that change, which stays
    /// when the deletion is rejected.
    /// </summary>
    internal Revision? Insertion
    {
        get => (detail as Nested)?.Insertion;
        init => detail = value is null ? MoveName : new Nested(MoveName, value);
    }

    private sealed record Nested(string? MoveName, Revision Insertion);
}

/// <summary>A tracked formatting change: who changed the formatting, when, and what it was before.</summary>
/// <param name="Author">Who made the change.</param>
/// <param name="Date">When, if known.</param>
/// <param name="OldFormat">The direct formatting before the change; a stand-alone copy.</param>
public sealed record FormatRevision(string Author, DateTimeOffset? Date, FormatBase OldFormat)
{
    /// <summary>
    /// Whether the change also changed the style: a run's character style or a paragraph's style. When it did,
    /// <see cref="OldStyle"/> is the style before, and rejecting the change puts it back.
    /// </summary>
    public bool StyleChanged { get; init; }

    /// <summary>
    /// The style before the change, when <see cref="StyleChanged"/> is set: a <see cref="CharacterStyle"/> for a run, a
    /// <see cref="ParagraphStyle"/> for a paragraph, or null for the document's default.
    /// </summary>
    public Style? OldStyle { get; init; }

    /// <summary>This revision with its old style and list in <paramref name="context"/>'s document, for a copy of its node.</summary>
    internal FormatRevision CopyFor(CloneContext context)
    {
        FormatRevision copy = OldStyle is null || OldStyle.Document == context.Target ? this : this with { OldStyle = context.Map(OldStyle) };
        if (OldFormat is ParagraphFormat format && format.GetRaw(ParagraphFormat.ListId) is List list && list != List.None && list.Document != context.Target)
        {
            ParagraphFormat old = new();
            old.CopyRaw(format);
            context.FixLists(old);
            copy = copy with { OldFormat = old };
        }

        return copy;
    }
}

/// <summary>Image bytes as a file stores them, with their media type, such as image/png or image/x-emf.</summary>
/// <param name="Bytes">The encoded image.</param>
/// <param name="ContentType">The media type.</param>
public sealed record ImageData(ReadOnlyMemory<byte> Bytes, string ContentType)
{
    /// <summary>Image data from a file's bytes, the media type guessed from its first bytes (PNG, JPEG, GIF, BMP, TIFF, WebP, EMF, WMF, EPS, SVG).</summary>
    public static ImageData FromBytes(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return new ImageData(bytes, GuessContentType(bytes));
    }

    /// <summary>
    /// A page of a PDF file as a picture: <paramref name="pdf"/> with the media type <c>application/pdf; page=N</c> (and a
    /// <c>box</c> parameter when <paramref name="box"/> is not the crop box). A PDF export places the page itself, with its
    /// text and vectors; other canvases and formats draw it as an image. The file is not read here; a page it does not have
    /// leaves the picture empty when drawn. Pass the same array for every page of one file, so it is read once and its
    /// fonts are written once.
    /// </summary>
    /// <example>
    /// <code>
    /// byte[] pdf = File.ReadAllBytes("drawing.pdf");
    /// ImageData second = ImageData.FromPdf(pdf, 2, PdfPageBox.TrimBox);
    /// </code>
    /// </example>
    /// <param name="pdf">The PDF file's bytes.</param>
    /// <param name="pageNumber">The page, counted from 1.</param>
    /// <param name="box">The page's box the picture shows: the crop box, as a viewer shows the page, by default.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageNumber"/> is less than 1, or <paramref name="box"/> is not one of the five boxes.</exception>
    public static ImageData FromPdf(ReadOnlyMemory<byte> pdf, int pageNumber = 1, Egap.Pdf.PdfPageBox box = Egap.Pdf.PdfPageBox.CropBox)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pageNumber, 1);
        if (!Enum.IsDefined(box))
        {
            throw new ArgumentOutOfRangeException(nameof(box), box, "Choose one of the page's five boxes.");
        }

        return new ImageData(pdf, Layout.PictureDrawers.PdfContentType(pageNumber - 1, box));
    }

    /// <summary>The media type of the image in <paramref name="bytes"/>, by its signature; application/octet-stream when unknown.</summary>
    public static string GuessContentType(ReadOnlySpan<byte> bytes)
    {
        return bytes switch
        {
            [0x89, (byte)'P', (byte)'N', (byte)'G', ..] => "image/png",
            [0xFF, 0xD8, ..] => "image/jpeg",
            [(byte)'G', (byte)'I', (byte)'F', ..] => "image/gif",
            [(byte)'B', (byte)'M', ..] => "image/bmp",
            [(byte)'I', (byte)'I', 42, 0, ..] or [(byte)'M', (byte)'M', 0, 42, ..] => "image/tiff",
            [(byte)'R', (byte)'I', (byte)'F', (byte)'F', _, _, _, _, (byte)'W', (byte)'E', (byte)'B', (byte)'P', ..] => "image/webp",
            [0x01, 0x00, 0x00, 0x00, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, 0x20, 0x45, 0x4D, 0x46, ..] => "image/x-emf",
            [0xD7, 0xCD, 0xC6, 0x9A, ..] or [0x01, 0x00, 0x09, 0x00, ..] or [0x02, 0x00, 0x09, 0x00, ..] => "image/x-wmf",
            [0xC5, 0xD0, 0xD3, 0xC6, ..] => "application/postscript",
            _ when LooksLikePostScript(bytes) => "application/postscript",
            _ when LooksLikeSvg(bytes) => "image/svg+xml",
            _ => "application/octet-stream",
        };
    }

    /// <summary>A PostScript (EPS) file: <c>%!PS</c>, after the whitespace some programs wrote before it.</summary>
    private static bool LooksLikePostScript(ReadOnlySpan<byte> bytes)
    {
        ReadOnlySpan<byte> head = bytes[..Math.Min(bytes.Length, 64)];
        return head.TrimStart(" \t\r\n"u8).StartsWith("%!PS"u8);
    }

    private static bool LooksLikeSvg(ReadOnlySpan<byte> bytes)
    {
        ReadOnlySpan<byte> head = bytes[..Math.Min(bytes.Length, 512)];
        return head.IndexOf("<svg"u8) >= 0;
    }
}
