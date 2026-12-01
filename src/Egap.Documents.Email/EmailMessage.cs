namespace Egap.Documents;

/// <summary>
/// An e-mail message as <see cref="EmailFormat.ReadMessage(string, EmailLoadOptions?)"/> reads it: its header fields, people,
/// date, subject and importance, the body it shows, and its attachments. Everything is decoded: encoded words (RFC 2047),
/// parameters (RFC 2231), transfer encodings and charsets.
/// </summary>
public sealed class EmailMessage
{
    internal EmailMessage()
    {
    }

    /// <summary>Every header field of the message, in order, with its value decoded and unfolded.</summary>
    public IReadOnlyList<EmailHeader> Headers { get; internal set; } = [];

    /// <summary>The authors (From). Usually one; RFC 5322 allows several.</summary>
    public IReadOnlyList<EmailAddress> From { get; internal set; } = [];

    /// <summary>Who sent the message on the authors' behalf (Sender), or null when it names nobody.</summary>
    public EmailAddress? Sender { get; internal set; }

    /// <summary>Where replies go (Reply-To).</summary>
    public IReadOnlyList<EmailAddress> ReplyTo { get; internal set; } = [];

    /// <summary>The primary recipients (To); members of a named group are listed one by one.</summary>
    public IReadOnlyList<EmailAddress> To { get; internal set; } = [];

    /// <summary>The copied recipients (Cc).</summary>
    public IReadOnlyList<EmailAddress> Cc { get; internal set; } = [];

    /// <summary>The blind-copied recipients (Bcc), which only a sender's own copy holds.</summary>
    public IReadOnlyList<EmailAddress> Bcc { get; internal set; } = [];

    /// <summary>When the message was sent (Date), with the sender's offset from UTC, or null when it gives none.</summary>
    public DateTimeOffset? Date { get; internal set; }

    /// <summary>The subject, or null when the message has none.</summary>
    public string? Subject { get; internal set; }

    /// <summary>The message's importance, from its Importance, X-Priority or Priority field.</summary>
    public EmailImportance Importance { get; internal set; }

    /// <summary>The Message-ID without its angle brackets, or null.</summary>
    public string? MessageId { get; internal set; }

    /// <summary>The HTML body, or null when the message has none.</summary>
    public string? HtmlBody { get; internal set; }

    /// <summary>
    /// The text body: plain text, with format=flowed lines (RFC 3676) joined into the paragraphs they stand for; null when the
    /// message has none; with an HTML body, the plain-text alternative sent beside it. A text/enriched body is not here but in
    /// <see cref="HtmlBody"/>, converted.
    /// </summary>
    public string? TextBody { get; internal set; }

    /// <summary>The attachments, in the order the message holds them, attached messages among them.</summary>
    public IReadOnlyList<EmailAttachment> Attachments { get; internal set; } = [];

    /// <summary>The pictures and files the HTML body shows (by cid: URL or Content-Location), which are not attachments.</summary>
    internal IReadOnlyList<EmailAttachment> Resources { get; set; } = [];

    /// <summary>The address the HTML body's relative URLs are read against (Content-Base or Content-Location), or null.</summary>
    internal Uri? BaseUri { get; set; }

    /// <summary>Whether <see cref="HtmlBody"/> came from a text/enriched body.</summary>
    internal bool HtmlFromEnriched { get; set; }

    /// <summary>To, Cc and Bcc as the header block shows them, groups by name ("Team: a; b", an empty group as "Team:").</summary>
    internal string ToText { get; set; } = "";

    internal string CcText { get; set; } = "";

    internal string BccText { get; set; } = "";

    /// <summary>
    /// The first value of a header field, decoded, or null when the message does not have it. Names are compared without
    /// regard to case.
    /// </summary>
    public string? GetHeader(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        foreach (EmailHeader header in Headers)
        {
            if (header.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return header.Value;
            }
        }

        return null;
    }
}

/// <summary>A header field of an e-mail message.</summary>
/// <param name="Name">The field's name as written, such as Subject or X-Mailer.</param>
/// <param name="Value">The value with encoded words decoded and folding removed.</param>
public sealed record EmailHeader(string Name, string Value);

/// <summary>A mailbox: a display name, when one is given, and an address.</summary>
/// <param name="Name">The display name with encoded words decoded, or null.</param>
/// <param name="Address">The address, such as ada@example.com.</param>
public sealed record EmailAddress(string? Name, string Address)
{
    /// <summary>The mailbox as people write it: <c>Name &lt;address&gt;</c>, or the address alone when there is no name.</summary>
    public override string ToString() => string.IsNullOrEmpty(Name) ? Address : $"{Name} <{Address}>";
}

/// <summary>How important a message's sender marked it.</summary>
public enum EmailImportance
{
    /// <summary>Not marked, or marked normal.</summary>
    Normal,

    /// <summary>Marked low (Importance: low, or X-Priority 4 or 5).</summary>
    Low,

    /// <summary>Marked high (Importance: high, X-Priority 1 or 2, or Priority: urgent).</summary>
    High,
}

/// <summary>A file attached to an e-mail message, or an attached message.</summary>
public sealed class EmailAttachment
{
    internal EmailAttachment(string fileName, string contentType, ReadOnlyMemory<byte> data)
    {
        FileName = fileName;
        ContentType = contentType;
        Data = data;
    }

    /// <summary>
    /// The file name the message gives (Content-Disposition's filename, else Content-Type's name), decoded; for an attached
    /// message without one, its subject. Never null; "attachment" when the message names nothing. It is the sender's text: it may
    /// hold folder names or characters a file system refuses, so take <see cref="Path.GetFileName(string)"/> of it, at least,
    /// before saving under it.
    /// </summary>
    public string FileName { get; }

    /// <summary>The media type in lower case, such as application/pdf.</summary>
    public string ContentType { get; }

    /// <summary>The size of the decoded file in bytes.</summary>
    public long Size => Data.Length;

    /// <summary>The Content-ID without its angle brackets, or null.</summary>
    public string? ContentId { get; internal init; }

    /// <summary>The Content-Location as written, or null.</summary>
    public string? ContentLocation { get; internal init; }

    /// <summary>Whether the sender marked it to be shown in the message (Content-Disposition: inline) rather than attached.</summary>
    public bool IsInline { get; internal init; }

    /// <summary>The decoded file.</summary>
    public ReadOnlyMemory<byte> Data { get; }

    /// <summary>The attached message, read the same way, for a message/rfc822 attachment; null for a file.</summary>
    public EmailMessage? Message { get; internal init; }
}
