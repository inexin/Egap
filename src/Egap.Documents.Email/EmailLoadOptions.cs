using System.Globalization;

namespace Egap.Documents;

/// <summary>How <see cref="EmailFormat"/> reads a message and lays it out as a document.</summary>
public sealed class EmailLoadOptions
{
    /// <summary>
    /// Whether the document starts with a header block, as Outlook prints a message in memo style: the sender's name over a
    /// thick rule, then From, Sent, To, Cc, Subject, Importance and Attachments. On by default.
    /// </summary>
    public bool IncludeHeader { get; init; } = true;

    /// <summary>The culture the Sent date is written in, as a long date and a short time; the current culture when null.</summary>
    public CultureInfo? Culture { get; init; }

    /// <summary>The time zone the Sent date is shown in; the computer's local time zone when null.</summary>
    public TimeZoneInfo? TimeZone { get; init; }

    /// <summary>What the document does with the message's attachments: lists their names in the header by default.</summary>
    public EmailAttachmentOptions Attachments { get; init; } = EmailAttachmentOptions.List;

    /// <summary>Writes each listed attachment's size after its name, such as "report.pdf (24 KB)". Off by default, as Outlook prints them.</summary>
    public bool AttachmentSizes { get; init; }

    /// <summary>
    /// Fetches what the HTML body links to outside the message (remote pictures, style sheets) by absolute URL, or returns
    /// null to leave it out. The reader fetches nothing by itself; pictures the message holds (cid: URLs and Content-Location)
    /// need no resolver. The synchronous methods call this one; the asynchronous ones call it only when
    /// <see cref="ResourceResolverAsync"/> is not set.
    /// </summary>
    public Func<Uri, byte[]?>? ResourceResolver { get; init; }

    /// <summary>
    /// Fetches what the HTML body links to outside the message asynchronously, for
    /// <see cref="EmailFormat.LoadAsync(string, EmailLoadOptions?, CancellationToken)"/>, which prefers it to
    /// <see cref="ResourceResolver"/> when both are set. It gets an absolute URL and the load's cancellation token and returns
    /// the bytes, or null to leave the resource out. Up to six fetches run at once, for up to three rounds while new addresses
    /// turn up, as <see cref="HtmlLoadOptions.ResourceResolverAsync"/> does. The synchronous methods refuse options with only
    /// this resolver set.
    /// </summary>
    public Func<Uri, CancellationToken, ValueTask<byte[]?>>? ResourceResolverAsync { get; init; }

    /// <summary>
    /// The limits kept on untrusted messages: the largest message (<see cref="DocumentLimits.MaxTotalSize"/>) and part
    /// (<see cref="DocumentLimits.MaxPartSize"/>), how many parts (<see cref="DocumentLimits.MaxEntries"/>) and how deep they
    /// and attached messages nest (<see cref="DocumentLimits.MaxDepth"/>).
    /// </summary>
    public DocumentLimits Limits { get; init; } = new();

    /// <summary>A copy with another synchronous resolver and the load's cancellation token in its limits.</summary>
    internal EmailLoadOptions With(Func<Uri, byte[]?>? resolver, CancellationToken cancellationToken) => new()
    {
        IncludeHeader = IncludeHeader,
        Culture = Culture,
        TimeZone = TimeZone,
        Attachments = Attachments,
        AttachmentSizes = AttachmentSizes,
        ResourceResolver = resolver,
        ResourceResolverAsync = ResourceResolverAsync,
        Limits = Limits.WithCancellation(cancellationToken),
    };
}

/// <summary>What the document made from a message does with its attachments.</summary>
[Flags]
public enum EmailAttachmentOptions
{
    /// <summary>Attachments are left out of the document; <see cref="EmailMessage.Attachments"/> still has them.</summary>
    None = 0,

    /// <summary>The header block's Attachments line names each attachment, attached messages by their subject.</summary>
    List = 1,

    /// <summary>
    /// The attachments go into <see cref="Document.Attachments"/>, which a PDF export embeds as file attachments (associated
    /// files in PDF/A-3 and PDF/A-4f; PDF/A-1, PDF/A-2 and PDF/A-4 leave them out with a warning).
    /// </summary>
    Embed = 2,

    /// <summary>
    /// The attachments Egap can show are drawn after the body, each from a new page under a heading with its name: PDF files
    /// page by page, pictures, documents <see cref="Document.Load(Stream)"/> reads (Word, OpenDocument, RTF and the formats
    /// registered add-ons read), plain text, and attached messages with their own header block. The others are named in a
    /// warning.
    /// </summary>
    Draw = 4,
}
