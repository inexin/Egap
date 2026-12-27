using System.Text;
using System.Text.RegularExpressions;
using System.Text.Unicode;

using Egap.Documents.Email.Msg;
using Egap.Documents.Html;

using MimeKit;
using MimeKit.Text;
using MimeKit.Tnef;

namespace Egap.Documents.Email;

/// <summary>
/// A parsed MIME message (RFC 5322, RFC 2045 to 2049) turned into an <see cref="EmailMessage"/>: its header fields, people and
/// date, the body a mail reader shows (HTML before plain text before enriched text, RFC 2046 5.1.4), the pictures that body
/// links to (RFC 2387, RFC 2392, RFC 2557) and the rest as attachments.
/// </summary>
internal sealed partial class EmailReader
{
    private readonly DocumentLimits limits;
    private long total;

    /// <summary>How many attached messages the one being read is inside.</summary>
    private int depth;

    /// <summary>Held while an attached message's bytes are written: the writes share the message's source stream.</summary>
    private readonly Lock writing = new();

    private EmailReader(DocumentLimits limits, int depth = 0)
    {
        this.limits = limits;
        this.depth = depth;
    }

    /// <summary>Reads a whole message file: EML as it is, or Apple Mail's EMLX, whose framing is taken off first.</summary>
    /// <exception cref="DocumentException">The bytes are not a message.</exception>
    /// <exception cref="DocumentLimitException">Past a limit.</exception>
    public static EmailMessage Read(byte[] bytes, int offset, int count, DocumentLimits limits)
    {
        (offset, count) = Emlx.Message(bytes, offset, count);

        // Not disposed: an attached message's bytes are written from it when first asked for.
        MimeMessage message = MimeInput.Parse(bytes, offset, count, limits);
        if (!message.Headers.Contains(HeaderId.From) && !message.Headers.Contains(HeaderId.Date) && !message.Headers.Contains(HeaderId.Subject)
            && !message.Headers.Contains(HeaderId.To) && !message.Headers.Contains(HeaderId.MimeVersion))
        {
            throw new DocumentException("The file is not an e-mail message: it has no From, To, Date, Subject or MIME-Version field.");
        }

        return new EmailReader(limits).Message(message);
    }

    private EmailMessage Message(MimeMessage message)
    {
        EmailMessage email = new()
        {
            Headers = [.. message.Headers.Select(h => new EmailHeader(h.Field, Clean(h.Value)))],
            From = Addresses(message.From),
            Sender = message.Sender is { } sender ? Address(sender) : null,
            ReplyTo = Addresses(message.ReplyTo),
            To = Addresses(message.To),
            Cc = Addresses(message.Cc),
            Bcc = Addresses(message.Bcc),
            Date = message.Headers.Contains(HeaderId.Date) && message.Date != DateTimeOffset.MinValue ? message.Date : null,
            Subject = message.Headers.Contains(HeaderId.Subject) ? Clean(message.Subject ?? "") : null,
            Importance = Importance(message),
            MessageId = message.MessageId is { Length: > 0 } id ? id : null,
            ToText = Shown(message.To),
            CcText = Shown(message.Cc),
            BccText = Shown(message.Bcc),
        };

        List<EmailSignature> signatures = [];
        List<(Multipart Parent, int Index, MimeEntity Child, bool Removed)> unwrapped = [];
        int before = opaque;
        deepest = opaque;
        MimeEntity? root = Unsigned(message.Body, signatures, email, unwrapped);
        opaque = deepest;
        email.Signatures = signatures;
        HashSet<MimeEntity> shown = [];
        List<MimePart> related = [];
        Body body = Choose(root, shown, related);
        if (body.Part is { } part)
        {
            string text = Text(part);
            switch (body.Kind)
            {
                case BodyKind.Html:
                    email.HtmlBody = text;
                    email.BaseUri = BaseUri(root, part);
                    break;
                case BodyKind.Text:
                    email.TextBody = PlainText(text, part);
                    break;
                case BodyKind.Enriched:
                    email.HtmlBody = EnrichedText.ToHtml(text, MimeInput.MediaType(part) == "text/richtext", limits.Cancellation);
                    email.HtmlFromEnriched = true;
                    break;
            }

            if (body.Plain is { } plain)
            {
                email.TextBody = PlainText(Text(plain), plain);
            }
        }

        // What the HTML links to is shown, not attached; a related part it does not link to is an attachment, as mail readers
        // list it.
        List<EmailAttachment> resources = [];
        if (email.HtmlBody is { } html && related.Count > 0)
        {
            // A part sent as an attachment is shown only when its cid: URL is used: a location alone may be its name in the text.
            bool[] linked = LinkedParts.Find(html,
                [.. related.Select(p => (MimeInput.ContentId(p), IsAttachment(p) ? null : MimeInput.ContentLocation(p)))], limits.Cancellation);
            for (int i = 0; i < related.Count; i++)
            {
                if (linked[i])
                {
                    resources.Add(Attachment(related[i]));
                    shown.Add(related[i]);
                }
            }
        }

        List<EmailAttachment> attachments = [];
        foreach (MimeEntity leaf in MimeInput.Leaves(root))
        {
            if (shown.Contains(leaf))
            {
                continue;
            }

            // Outlook's winmail.dat carries the message as Outlook wrote it: its body, when richer, and its attachments stand
            // in for the file, as Outlook shows them.
            if (leaf is TnefPart tnef && Tnef(tnef) is { } inner)
            {
                if (inner.HtmlBody is not null || inner.RtfBody is not null || (email.HtmlBody is null && email.TextBody is null))
                {
                    email.HtmlBody = inner.HtmlBody;
                    email.RtfBody = inner.RtfBody;
                    email.TextBody = inner.TextBody ?? email.TextBody;
                    email.BaseUri = inner.BaseUri;
                    email.HtmlFromEnriched = inner.HtmlFromEnriched;
                    resources.AddRange(inner.Resources);
                }

                attachments.AddRange(inner.Attachments);
                continue;
            }

            attachments.Add(Attachment(leaf));
        }

        email.Resources = resources;
        email.Attachments = attachments;

        // The message as it came, for an attached message's bytes.
        opaque = before;
        for (int i = unwrapped.Count - 1; i >= 0; i--)
        {
            (Multipart parent, int index, MimeEntity child, bool removed) = unwrapped[i];
            if (removed)
            {
                parent.Insert(index, child);
            }
            else
            {
                parent[index] = child;
            }
        }

        return email;
    }

    /// <summary>How deep winmail.dat files are opened inside each other's attachments.</summary>
    private const int MaxTnefDepth = 4;

    private int tnefDepth;

    /// <summary>
    /// A winmail.dat file ([MS-OXTNEF]) read as a message of its own, through MimeKit's TNEF reader: its RTF body, which the
    /// reader decompresses, goes through Egap's RTF reader or unwraps to the HTML or text it wraps, as an MSG file's does. Null
    /// when it cannot be read or is nested too deep; it then stays an attachment.
    /// </summary>
    private EmailMessage? Tnef(TnefPart part)
    {
        if (tnefDepth >= MaxTnefDepth)
        {
            return null;
        }

        TnefConversionResult result;
        byte[]? rtf = null;
        bool hadHtml;
        try
        {
            // The reader makes the best of a damaged file; one that ends early or is not TNEF stays a file.
            byte[] bytes = MimeInput.Body(part, limits);
            TnefOptions options = new()
            {
                MaxPropertyValueLength = (int)Math.Min(limits.MaxPartSize, int.MaxValue),
                MaxTotalDataBytes = Math.Min(limits.MaxTotalSize, int.MaxValue),
                MaxNestingDepth = MaxTnefDepth,
            };
            FatalTnef logger = new();
            using TnefReader reader = new(new MemoryStream(bytes, writable: false), options, leaveOpen: false) { ComplianceLogger = logger };
            using TnefMessage tnef = TnefMessage.Load(reader);
            if (logger.Fatal)
            {
                return null;
            }

            // The RTF body goes through Egap's RTF reader, not into the text and HTML the converter makes of it.
            hadHtml = tnef.HtmlBody is not null;
            if (tnef.RtfBody is { } body)
            {
                using Stream decoded = body.OpenDecodedRead();
                using MemoryStream copy = new();
                decoded.CopyTo(copy);
                rtf = copy.ToArray();
                Count(rtf.Length);
            }

            result = tnef.ConvertToMime(new TnefConversionOptions { GenerateCalendar = false });
        }
        catch (Exception e) when (e is TnefException or FormatException or ArgumentException or InvalidOperationException
            or NotSupportedException or IOException or OverflowException or IndexOutOfRangeException)
        {
            return null;
        }

        // Not disposed, as above: what is attached to it may be written later.
        {
            tnefDepth++;
            EmailMessage inner;
            try
            {
                inner = Message(result.Message);
            }
            finally
            {
                tnefDepth--;
            }

            if (rtf is not null && !hadHtml)
            {
                inner.HtmlBody = null;
                switch (RtfUnwrap.Kind(rtf))
                {
                    case RtfBodyKind.Html:
                        inner.HtmlBody = RtfUnwrap.Unwrap(rtf, html: true, limits);
                        break;
                    case RtfBodyKind.Text:
                        inner.TextBody = RtfUnwrap.Unwrap(rtf, html: false, limits);
                        break;
                    default:
                        inner.RtfBody = rtf;
                        break;
                }
            }

            return inner;
        }
    }

    /// <summary>Notes the TNEF problems after which a file is not read as a message: one that ends early or is not TNEF.</summary>
    private sealed class FatalTnef : ITnefComplianceLogger
    {
        public bool Fatal { get; private set; }

        public void Log(in TnefComplianceIssue issue)
        {
            if (issue.Violation is TnefComplianceViolation.TruncatedStream or TnefComplianceViolation.InvalidSignature)
            {
                Fatal = true;
            }
        }
    }

    private static string PlainText(string text, MimePart part) =>
        part.ContentType.Format?.Equals("flowed", StringComparison.OrdinalIgnoreCase) == true ? Unflow(text, part) : text;

    private enum BodyKind
    {
        None,
        Enriched,
        Text,
        Html,
    }

    /// <summary>The part shown, its kind, and the plain-text alternative passed over for it, if any.</summary>
    private readonly record struct Body(MimePart? Part, BodyKind Kind, MimePart? Plain = null);

    /// <summary>
    /// The part a mail reader shows for <paramref name="entity"/>; it and the alternatives passed over go into
    /// <paramref name="shown"/>, and the parts of a multipart/related it is the root of into <paramref name="related"/>.
    /// </summary>
    private static Body Choose(MimeEntity? entity, HashSet<MimeEntity> shown, List<MimePart> related, bool alternative = false)
    {
        switch (entity)
        {
            case null:
                return default;

            case MultipartAlternative choices:
                {
                    // The last alternative of the richest kind (RFC 2046 5.1.4: the parts go from plainest to richest).
                    Body best = default;
                    MimePart? plain = null;
                    List<MimePart> bestRelated = [];
                    HashSet<MimeEntity> passed = [];
                    List<(HashSet<MimeEntity> Shown, List<MimePart> Related)> branches = [];
                    bool bestNamed = false;
                    foreach (MimeEntity part in choices)
                    {
                        HashSet<MimeEntity> partShown = [];
                        List<MimePart> partRelated = [];
                        Body body = Choose(part, partShown, partRelated, alternative: true);
                        if (body.Kind == BodyKind.None)
                        {
                            // A calendar or other alternative no reader here shows: neither the body nor an attachment.
                            // A file in it (a PDF, say) is an attachment all the same.
                            AddUnshown(part, passed);
                            continue;
                        }

                        branches.Add((partShown, partRelated));
                        if (body.Kind == BodyKind.Text)
                        {
                            plain = body.Part;
                        }

                        // Of two of a kind, one that names no file is the body before one that does.
                        bool named = body.Part?.FileName is not null;
                        if (body.Kind > best.Kind || (body.Kind == best.Kind && (!named || bestNamed)))
                        {
                            bestNamed = named;
                            best = body;
                            bestRelated = partRelated;
                        }
                    }

                    // Of a branch passed over, its body is not shown and the pictures that went with it are not attached;
                    // every other file in it is.
                    foreach ((HashSet<MimeEntity> partShown, List<MimePart> partRelated) in branches)
                    {
                        passed.UnionWith(partShown);
                        if (partRelated != bestRelated)
                        {
                            passed.UnionWith(partRelated.Where(p => !IsAttachment(p)));
                        }
                    }

                    // With no body among them, the parts are what the message has to show, so each is listed as an attachment.
                    if (best.Kind != BodyKind.None)
                    {
                        shown.UnionWith(passed);
                    }

                    related.AddRange(bestRelated);
                    return best with { Plain = best.Kind == BodyKind.Text ? null : plain ?? best.Plain };
                }

            case MultipartRelated multipartRelated:
                {
                    MimeEntity? root = multipartRelated.Root ?? (multipartRelated.Count > 0 ? multipartRelated[0] : null);
                    Body body = Choose(root, shown, related, alternative);
                    foreach (MimeEntity part in MimeInput.Leaves(multipartRelated))
                    {
                        if (part is MimePart leaf && !shown.Contains(leaf))
                        {
                            related.Add(leaf);
                        }
                    }

                    return body;
                }

            case Multipart multipart:
                {
                    // multipart/mixed and the rest: the first part that is a body is the body; the others are attachments.
                    foreach (MimeEntity part in multipart)
                    {
                        if (part is Multipart || IsBodyText(part))
                        {
                            Body body = Choose(part, shown, related);
                            if (body.Kind != BodyKind.None)
                            {
                                return body;
                            }
                        }
                    }

                    return default;
                }

            case MimePart part when IsBodyText(part, alternative):
                shown.Add(part);
                return new Body(part, MimeInput.MediaType(part) switch
                {
                    "text/html" or "application/xhtml+xml" => BodyKind.Html,
                    "text/enriched" or "text/richtext" => BodyKind.Enriched,
                    _ => BodyKind.Text,
                });

            default:
                return default;
        }
    }

    /// <summary>
    /// Whether a part is text a mail reader shows as the body rather than a file attached as text. A file name makes it a file,
    /// except inside multipart/alternative, whose parts are renderings of the body however a mailer names them.
    /// </summary>
    private static bool IsBodyText(MimeEntity entity, bool alternative = false) =>
        entity is MimePart part
        && MimeInput.MediaType(part) is "text/html" or "application/xhtml+xml" or "text/plain" or "text/enriched" or "text/richtext"
        && part.ContentDisposition?.Disposition?.Equals(ContentDisposition.Attachment, StringComparison.OrdinalIgnoreCase) != true
        && (alternative || part.FileName is null);

    /// <summary>What a mail reader neither shows nor lists of an alternative it has no use for: its text and calendar parts.</summary>
    private static void AddUnshown(MimeEntity entity, HashSet<MimeEntity> set)
    {
        foreach (MimeEntity leaf in MimeInput.Leaves(entity))
        {
            if (!IsAttachment(leaf) && (MimeInput.MediaType(leaf) == "application/ics" || MimeInput.MediaType(leaf).StartsWith("text/", StringComparison.Ordinal)))
            {
                set.Add(leaf);
            }
        }
    }

    private static bool IsAttachment(MimeEntity entity) =>
        entity.ContentDisposition?.Disposition?.Equals(ContentDisposition.Attachment, StringComparison.OrdinalIgnoreCase) == true;

    private EmailAttachment Attachment(MimeEntity entity)
    {
        string type = MimeInput.MediaType(entity);
        bool inline = entity.ContentDisposition?.Disposition?.Equals(ContentDisposition.Inline, StringComparison.OrdinalIgnoreCase) == true;
        if (entity is MessagePart { Message: { } inner })
        {
            // Its bytes count toward the total now, though they are kept only when asked for: what reads every attachment
            // at every level then holds no more than the limit.
            long length = Measure(inner);
            depth++;
            EmailMessage nested = Message(inner);
            depth--;
            string name = entity.ContentDisposition?.FileName ?? entity.ContentType.Name ?? nested.Subject ?? "";
            return new EmailAttachment(Clean(name) is { Length: > 0 } clean ? clean : "message", type, () => Raw(inner), length)
            {
                ContentId = MimeInput.ContentId(entity),
                ContentLocation = MimeInput.ContentLocation(entity),
                IsInline = inline,
                Message = nested,
            };
        }

        byte[] data = entity is MimePart part ? Decoded(part) : [];
        string fileName = entity is MimePart named ? named.FileName ?? "" : "";
        return new EmailAttachment(Clean(fileName) is { Length: > 0 } file ? file : "attachment", type, data)
        {
            ContentId = MimeInput.ContentId(entity),
            ContentLocation = MimeInput.ContentLocation(entity),
            IsInline = inline,
            Charset = (entity as MimePart)?.ContentType.Charset,
        };
    }

    /// <summary>
    /// An attached message as its own bytes, as a mail reader saves it. Written only when asked for: a copy kept of each of
    /// many messages inside each other would take their size times their number.
    /// </summary>
    private byte[] Raw(MimeMessage message)
    {
        lock (writing)
        {
            using MemoryStream stream = new();
            message.WriteTo(stream);
            return stream.ToArray();
        }
    }

    private byte[] Decoded(MimePart part)
    {
        byte[] data = MimeInput.Body(part, limits);
        Count(data.Length);
        return data;
    }

    /// <summary>Counts an attached message's bytes toward the limit without keeping them, and returns how many they are.</summary>
    private long Measure(MimeMessage message)
    {
        using Tally tally = new(this);
        message.WriteTo(tally);
        return tally.Length;
    }

    /// <summary>A stream that keeps nothing: it counts what is written toward the limit, stopping the write once past it.</summary>
    private sealed class Tally(EmailReader reader) : Stream
    {
        private long length;

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => length;

        public override long Position
        {
            get => length;
            set => throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count) => Add(count);

        public override void Write(ReadOnlySpan<byte> buffer) => Add(buffer.Length);

        public override void WriteByte(byte value) => Add(1);

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        private void Add(int count)
        {
            length += count;
            reader.Count(count);
        }
    }

    private void Count(long length)
    {
        total += length;
        if (total > limits.MaxTotalSize)
        {
            throw new DocumentLimitException($"The message's parts add up to more than the limit of {limits.MaxTotalSize} bytes.");
        }
    }

    /// <summary>
    /// A text part's text: in the charset it names; without one (or one nobody knows), UTF-8 when the bytes are valid UTF-8,
    /// else an HTML page's own meta charset, else windows-1252, as mail readers guess.
    /// </summary>
    private string Text(MimePart part)
    {
        byte[] bytes = Decoded(part);
        if (part.ContentType.Charset is { } charset && MimeInput.Charset(charset) is { } named)
        {
            return Bom(named.GetString(bytes));
        }

        if (Utf8.IsValid(bytes))
        {
            return Bom(Encoding.UTF8.GetString(bytes));
        }

        if (MimeInput.MediaType(part) == "text/html"
            && MetaCharset().Match(Encoding.Latin1.GetString(bytes, 0, Math.Min(bytes.Length, 4096))) is { Success: true } meta
            && MimeInput.Charset(meta.Groups[1].Value) is { } declared)
        {
            return declared.GetString(bytes);
        }

        return (MimeInput.Charset("windows-1252") ?? Encoding.Latin1).GetString(bytes);

        static string Bom(string text) => text.StartsWith('﻿') ? text[1..] : text;
    }

    [GeneratedRegex("""charset\s*=\s*["']?([A-Za-z0-9_.:-]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex MetaCharset();

    /// <summary>Format=flowed text (RFC 3676) with its soft line breaks taken out, DelSp=yes honoured.</summary>
    private static string Unflow(string text, MimePart part)
    {
        FlowedToText converter = new()
        {
            DeleteSpace = part.ContentType.Parameters["delsp"]?.Equals("yes", StringComparison.OrdinalIgnoreCase) == true,
        };

        return converter.Convert(text);
    }

    private static Uri? BaseUri(MimeEntity? root, MimePart html)
    {
        foreach (MimeEntity? entity in new MimeEntity?[] { html, root })
        {
            if (entity?.Headers[HeaderId.ContentBase] is { Length: > 0 } contentBase && Uri.TryCreate(contentBase.Trim(), UriKind.Absolute, out Uri? uri))
            {
                return uri;
            }

            if (entity is not null && MimeInput.ContentLocation(entity) is { } location && Uri.TryCreate(location, UriKind.Absolute, out uri))
            {
                return uri;
            }
        }

        return null;
    }

    private static EmailImportance Importance(MimeMessage message)
    {
        if (message.Headers[HeaderId.Importance]?.Trim() is { Length: > 0 } importance)
        {
            if (importance.StartsWith("high", StringComparison.OrdinalIgnoreCase))
            {
                return EmailImportance.High;
            }

            if (importance.StartsWith("low", StringComparison.OrdinalIgnoreCase))
            {
                return EmailImportance.Low;
            }

            return EmailImportance.Normal;
        }

        // X-Priority: 1 (highest) to 5 (lowest), as Outlook and most mailers write it.
        if (message.Headers[HeaderId.XPriority]?.TrimStart() is [>= '1' and <= '5' and var digit, ..])
        {
            return digit switch
            {
                '1' or '2' => EmailImportance.High,
                '4' or '5' => EmailImportance.Low,
                _ => EmailImportance.Normal,
            };
        }

        if (message.Headers["X-MSMail-Priority"]?.Trim() is { Length: > 0 } msmail)
        {
            return msmail.StartsWith("high", StringComparison.OrdinalIgnoreCase) ? EmailImportance.High
                : msmail.StartsWith("low", StringComparison.OrdinalIgnoreCase) ? EmailImportance.Low : EmailImportance.Normal;
        }

        return message.Headers[HeaderId.Priority]?.Trim().ToLowerInvariant() switch
        {
            "urgent" => EmailImportance.High,
            "non-urgent" => EmailImportance.Low,
            _ => EmailImportance.Normal,
        };
    }

    internal static List<EmailAddress> Addresses(InternetAddressList list)
    {
        List<EmailAddress> addresses = [];
        foreach (MailboxAddress mailbox in list.Mailboxes)
        {
            addresses.Add(Address(mailbox));
        }

        return addresses;
    }

    /// <summary>
    /// Recipients as Outlook's header block writes them: each by display name, or by address where there is none, joined by
    /// "; "; a group as its name, a colon and its members ("Team: carol@example.com; Dave Doe"), an empty one as "Team:".
    /// </summary>
    internal static string Shown(InternetAddressList list)
    {
        StringBuilder text = new();
        foreach (InternetAddress address in list)
        {
            if (text.Length > 0)
            {
                text.Append("; ");
            }

            if (address is GroupAddress group)
            {
                text.Append(Clean(group.Name ?? "")).Append(':');
                if (group.Members.Count > 0)
                {
                    text.Append(' ').Append(Shown(group.Members));
                }
            }
            else if (address is MailboxAddress mailbox)
            {
                EmailAddress shown = Address(mailbox);
                text.Append(shown.Name ?? shown.Address);
            }
        }

        return text.ToString();
    }

    private static EmailAddress Address(MailboxAddress mailbox) =>
        new(Clean(mailbox.Name ?? "") is { Length: > 0 } name ? name : null, mailbox.Address ?? "");

    /// <summary>A decoded header value with control characters a header cannot show (left over from bad encodings) taken out.</summary>
    internal static string Clean(string value)
    {
        if (!value.AsSpan().ContainsAnyInRange('\0', '\u001f'))
        {
            return value.Trim();
        }

        StringBuilder text = new(value.Length);
        foreach (char c in value)
        {
            if (c is '\t' or '\r' or '\n')
            {
                text.Append(' ');
            }
            else if (!char.IsControl(c))
            {
                text.Append(c);
            }
        }

        return text.ToString().Trim();
    }
}
