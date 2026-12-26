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

    /// <summary>
    /// Who signed the message with S/MIME (RFC 8551), as the signatures name them: a multipart/signed message or an opaque
    /// signed one, whose content is read as the message. Egap reads the signatures but does not check them: a name here says
    /// nothing about whether the message was changed or who really sent it. Empty when the message is not signed.
    /// </summary>
    public IReadOnlyList<EmailSignature> Signatures { get; internal set; } = [];

    /// <summary>
    /// Whether the message, or a part of it, is encrypted with S/MIME (enveloped data). Egap does not decrypt: what is
    /// encrypted is left out, and reading the message as a document warns of it.
    /// </summary>
    public bool IsEncrypted { get; internal set; }

    /// <summary>
    /// The Outlook item's message class, such as IPM.Note, IPM.Appointment or IPM.Schedule.Meeting.Request, for a message read
    /// from an MSG file; null for one read from EML.
    /// </summary>
    public string? MessageClass { get; internal set; }

    /// <summary>The appointment or meeting an Outlook calendar item or meeting message describes, or null for a mail message.</summary>
    public EmailAppointment? Appointment { get; internal set; }

    /// <summary>An MSG file's body when it is RTF of its own (not HTML or text Outlook wrapped in RTF), as RTF.</summary>
    internal byte[]? RtfBody { get; set; }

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

/// <summary>
/// The appointment an Outlook calendar item (IPM.Appointment) or meeting message (IPM.Schedule.Meeting.*) describes, from
/// its calendar properties ([MS-OXOCAL]).
/// </summary>
public sealed class EmailAppointment
{
    internal EmailAppointment()
    {
    }

    /// <summary>When it starts, in UTC, or null when the item gives no start.</summary>
    public DateTimeOffset? Start { get; internal set; }

    /// <summary>When it ends, in UTC, or null when the item gives no end.</summary>
    public DateTimeOffset? End { get; internal set; }

    /// <summary>Where it takes place, or null.</summary>
    public string? Location { get; internal set; }

    /// <summary>Whether it is an all-day event.</summary>
    public bool IsAllDay { get; internal set; }

    /// <summary>Whether it is a meeting, with attendees, rather than an appointment of one person's.</summary>
    public bool IsMeeting { get; internal set; }

    /// <summary>How it recurs as Outlook describes it, such as "every Tuesday from 10:00 to 11:00", or null when it does not.</summary>
    public string? Recurrence { get; internal set; }

    /// <summary>How often it recurs, or <see cref="EmailRecurrence.None"/> when it does not.</summary>
    public EmailRecurrence Frequency { get; internal set; }

    /// <summary>How the time shows in the calendar.</summary>
    public EmailBusyStatus ShowTimeAs { get; internal set; } = EmailBusyStatus.Busy;

    /// <summary>The meeting's status for the calendar's owner: organizer, accepted, declined and so on.</summary>
    public EmailMeetingStatus MeetingStatus { get; internal set; }

    /// <summary>Who organizes it, by display name, or null.</summary>
    public string? Organizer { get; internal set; }
}

/// <summary>How often an appointment recurs (its recurrence pattern's frequency).</summary>
public enum EmailRecurrence
{
    /// <summary>It does not recur, or the item does not say how.</summary>
    None,

    /// <summary>Daily.</summary>
    Daily,

    /// <summary>Weekly.</summary>
    Weekly,

    /// <summary>Monthly.</summary>
    Monthly,

    /// <summary>Yearly.</summary>
    Yearly,
}

/// <summary>How an appointment's time shows in a calendar (PidLidBusyStatus).</summary>
public enum EmailBusyStatus
{
    /// <summary>Free.</summary>
    Free = 0,

    /// <summary>Tentative.</summary>
    Tentative = 1,

    /// <summary>Busy.</summary>
    Busy = 2,

    /// <summary>Out of office.</summary>
    OutOfOffice = 3,

    /// <summary>Working elsewhere.</summary>
    WorkingElsewhere = 4,
}

/// <summary>A meeting's status for the calendar's owner (PidLidResponseStatus).</summary>
public enum EmailMeetingStatus
{
    /// <summary>None given.</summary>
    None = 0,

    /// <summary>The owner organizes the meeting.</summary>
    Organizer = 1,

    /// <summary>Tentatively accepted.</summary>
    Tentative = 2,

    /// <summary>Accepted.</summary>
    Accepted = 3,

    /// <summary>Declined.</summary>
    Declined = 4,

    /// <summary>Not yet responded to.</summary>
    NotResponded = 5,
}

/// <summary>A file attached to an e-mail message, or an attached message.</summary>
public sealed class EmailAttachment
{
    private readonly ReadOnlyMemory<byte> data;
    private readonly Lazy<byte[]>? later;
    private readonly long length;

    internal EmailAttachment(string fileName, string contentType, ReadOnlyMemory<byte> data)
    {
        FileName = fileName;
        ContentType = contentType;
        this.data = data;
    }

    /// <summary>
    /// An attachment whose bytes are written when first asked for, as an attached message's are; <paramref name="length"/>
    /// is how many they are when that is known without writing them.
    /// </summary>
    internal EmailAttachment(string fileName, string contentType, Func<byte[]> data, long? length = null)
    {
        FileName = fileName;
        ContentType = contentType;
        later = new Lazy<byte[]>(data);
        this.length = length ?? -1;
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
    public long Size => later is null ? data.Length : length >= 0 ? length : later.Value.Length;

    /// <summary>The Content-ID without its angle brackets, or null.</summary>
    public string? ContentId { get; internal init; }

    /// <summary>The Content-Location as written, or null.</summary>
    public string? ContentLocation { get; internal init; }

    /// <summary>Whether the sender marked it to be shown in the message (Content-Disposition: inline) rather than attached.</summary>
    public bool IsInline { get; internal init; }

    /// <summary>The decoded file. An attached message's file is made when this or <see cref="Size"/> is first read.</summary>
    public ReadOnlyMemory<byte> Data => later is null ? data : later.Value;

    /// <summary>The attached message, read the same way, for a message/rfc822 attachment; null for a file.</summary>
    public EmailMessage? Message { get; internal init; }

    /// <summary>The charset a text attachment's part names, or null.</summary>
    internal string? Charset { get; init; }

    /// <summary>An MSG attachment's icon as the sender's Outlook drew it (PidTagAttachRendering, a Windows metafile), or null.</summary>
    internal byte[]? Rendering { get; init; }

    /// <summary>Where an MSG attachment stands in the body's text (PidTagRenderingPosition); -1 when it is not placed.</summary>
    internal int RenderingPosition { get; init; } = -1;

    /// <summary>Whether an MSG attachment is hidden from the attachment well (PidTagAttachmentHidden).</summary>
    internal bool Hidden { get; init; }
}

/// <summary>An S/MIME signature on a message (<see cref="EmailMessage.Signatures"/>), read but not checked.</summary>
/// <param name="Name">The signer's name from their certificate, or null when the signature carries no certificate for them.</param>
/// <param name="Address">The signer's e-mail address from their certificate, or null.</param>
/// <param name="SigningTime">When the signer's software says it signed, or null when it does not say.</param>
public sealed record EmailSignature(string? Name, string? Address, DateTimeOffset? SigningTime);
