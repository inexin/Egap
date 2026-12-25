using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Unicode;

using Egap.Documents.Html;
using Egap.Documents.Office;

using MimeKit;

namespace Egap.Documents.Email.Msg;

/// <summary>
/// An Outlook MSG file ([MS-OXMSG]: a compound file of the item's properties, its recipients, attachments and embedded
/// messages) read into an <see cref="EmailMessage"/>, as <see cref="EmailReader"/> reads EML: its people, dates, subject and
/// importance; the body Outlook shows (PidTagHtml, else the RTF body, unwrapped to HTML or text when Outlook wrapped them
/// ([MS-OXRTFEX]), else PidTagBody); the pictures the HTML links to; the attachments, embedded messages read the same way; and
/// for a calendar item or meeting message, its appointment ([MS-OXOCAL]).
/// </summary>
internal sealed partial class MsgReader
{
    private const string Properties = "__properties_version1.0";
    private const string NameStorage = "__nameid_version1.0";

    // [MS-OXPROPS] property ids.
    private const ushort PidTagImportance = 0x0017;
    private const ushort PidTagMessageClass = 0x001A;
    private const ushort PidTagSubject = 0x0037;
    private const ushort PidTagClientSubmitTime = 0x0039;
    private const ushort PidTagSentRepresentingName = 0x0042;
    private const ushort PidTagSentRepresentingEmailAddress = 0x0065;
    private const ushort PidTagTransportMessageHeaders = 0x007D;
    private const ushort PidTagSenderName = 0x0C1A;
    private const ushort PidTagSenderEmailAddress = 0x0C1F;
    private const ushort PidTagRecipientType = 0x0C15;
    private const ushort PidTagDisplayBcc = 0x0E02;
    private const ushort PidTagDisplayCc = 0x0E03;
    private const ushort PidTagDisplayTo = 0x0E04;
    private const ushort PidTagBody = 0x1000;
    private const ushort PidTagRtfCompressed = 0x1009;
    private const ushort PidTagAttachRendering = 0x3709;
    private const ushort PidTagRenderingPosition = 0x370B;
    private const ushort PidTagAttachmentHidden = 0x7FFE;

    /// <summary>The largest attachment icon kept, in bytes; Outlook's are a few kilobytes.</summary>
    private const int MaxRendering = 1 << 20;
    private const ushort PidTagHtml = 0x1013;
    private const ushort PidTagNativeBody = 0x1016;
    private const ushort PidTagInternetMessageId = 0x1035;
    private const ushort PidTagDisplayName = 0x3001;
    private const ushort PidTagEmailAddress = 0x3003;
    private const ushort PidTagAttachDataBinary = 0x3701;
    private const ushort PidTagAttachFilename = 0x3704;
    private const ushort PidTagAttachMethod = 0x3705;
    private const ushort PidTagAttachLongFilename = 0x3707;
    private const ushort PidTagAttachMimeTag = 0x370E;
    private const ushort PidTagAttachContentId = 0x3712;
    private const ushort PidTagAttachContentLocation = 0x3713;
    private const ushort PidTagSmtpAddress = 0x39FE;
    private const ushort PidTagInternetCodepage = 0x3FDE;
    private const ushort PidTagMessageCodepage = 0x3FFD;
    private const ushort PidTagSenderSmtpAddress = 0x5D01;
    private const ushort PidTagSentRepresentingSmtpAddress = 0x5D02;

    // PSETID_Appointment's named properties ([MS-OXOCAL] 2.2.1).
    private static readonly Guid Appointment = new("00062002-0000-0000-C000-000000000046");
    private const uint PidLidBusyStatus = 0x8205;
    private const uint PidLidLocation = 0x8208;
    private const uint PidLidAppointmentStartWhole = 0x820D;
    private const uint PidLidAppointmentEndWhole = 0x820E;
    private const uint PidLidAppointmentSubType = 0x8215;
    private const uint PidLidAppointmentRecur = 0x8216;
    private const uint PidLidAppointmentStateFlags = 0x8217;
    private const uint PidLidResponseStatus = 0x8218;
    private const uint PidLidRecurring = 0x8223;
    private const uint PidLidRecurrencePattern = 0x8232;

    private static readonly Guid PsMapi = new("00020328-0000-0000-C000-000000000046");
    private static readonly Guid PsPublicStrings = new("00020329-0000-0000-C000-000000000046");

    private readonly CompoundFile file;
    private readonly DocumentLimits limits;
    private readonly Dictionary<(Guid Set, uint Id), ushort> named = [];

    /// <summary>The streams counted toward <see cref="DocumentLimits.MaxTotalSize"/> so far, each once.</summary>
    private readonly HashSet<CompoundFileEntry> counted = new(ReferenceEqualityComparer.Instance);

    /// <summary>Held while an embedded message's file is written: the writes share the compound file.</summary>
    private readonly Lock writing = new();
    private long total;

    /// <summary>The most characters kept of a name or an address.</summary>
    private const int MaxNameLength = 4096;

    private MsgReader(CompoundFile file, DocumentLimits limits)
    {
        this.file = file;
        this.limits = limits;
    }

    /// <summary>Whether a compound file is an MSG file: one with a property stream at its root ([MS-OXMSG] 2.4).</summary>
    public static bool IsMessage(CompoundFile file) => file.Find(Properties) is { Type: CompoundFileEntryType.Stream };

    /// <summary>Reads an MSG file.</summary>
    /// <exception cref="DocumentException">The bytes are not an MSG file.</exception>
    /// <exception cref="DocumentLimitException">Past a limit.</exception>
    public static EmailMessage Read(byte[] bytes, int offset, int count, DocumentLimits limits)
    {
        CompoundFile file = CompoundFile.Read(new MemoryStream(bytes, offset, count, writable: false), limits);
        if (!IsMessage(file))
        {
            throw new DocumentException("The file is a compound file but not an Outlook message: it has no __properties_version1.0 stream.");
        }

        MsgReader reader = new(file, limits);
        reader.ReadNames();
        return reader.Message("", 32, 0);
    }

    /// <summary>
    /// The named-property map ([MS-OXMSG] 2.2.3): entry i of the entry stream names property 0x8000 + i by a property set and
    /// a number (or a string, which nothing here needs).
    /// </summary>
    private void ReadNames()
    {
        byte[]? guids = file.Find($"{NameStorage}/__substg1.0_00020102") is { Type: CompoundFileEntryType.Stream } g ? ReadStream(g) : null;
        byte[]? entries = file.Find($"{NameStorage}/__substg1.0_00030102") is { Type: CompoundFileEntryType.Stream } e ? ReadStream(e) : null;
        if (entries is null)
        {
            return;
        }

        for (int at = 0; at + 8 <= entries.Length; at += 8)
        {
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(entries.AsSpan(at));
            uint indexAndKind = BinaryPrimitives.ReadUInt32LittleEndian(entries.AsSpan(at + 4));
            if ((indexAndKind & 1) != 0)
            {
                continue; // named by a string
            }

            int guidIndex = (int)((indexAndKind >> 1) & 0x7FFF);
            Guid set = guidIndex switch
            {
                1 => PsMapi,
                2 => PsPublicStrings,
                _ when guids is not null && (guidIndex - 3) * 16 + 16 <= guids.Length && guidIndex >= 3 => new Guid(guids.AsSpan((guidIndex - 3) * 16, 16)),
                _ => Guid.Empty,
            };
            named.TryAdd((set, id), (ushort)(0x8000 + (indexAndKind >> 16)));
        }
    }

    private ushort? Named(Guid set, uint id) => named.TryGetValue((set, id), out ushort property) ? property : null;

    private EmailMessage Message(string storage, int headerSize, int depth)
    {
        if (depth > limits.MaxDepth)
        {
            throw new DocumentLimitException($"The message's embedded messages nest more than {limits.MaxDepth} deep.");
        }

        MsgProperties properties = MsgProperties.Read(file, storage, headerSize, ReadStream);
        Encoding ansi = properties.CodePage(PidTagMessageCodepage) ?? properties.CodePage(PidTagInternetCodepage) ?? MimeInput.CodePage(1252) ?? Encoding.Latin1;
        properties.Ansi = ansi;

        EmailMessage email = new()
        {
            MessageClass = properties.String(PidTagMessageClass),
            Subject = properties.String(PidTagSubject) is { } subject ? EmailReader.Clean(subject) : null,
            Date = properties.Time(PidTagClientSubmitTime),
            Importance = properties.Int(PidTagImportance) switch
            {
                0 => EmailImportance.Low,
                2 => EmailImportance.High,
                _ => EmailImportance.Normal,
            },
            MessageId = properties.String(PidTagInternetMessageId)?.Trim().TrimStart('<').TrimEnd('>') is { Length: > 0 } id ? id : null,
        };

        // The people: who the item is from (sent representing), and the sender when someone else sent it.
        EmailAddress? representing = Person(properties, PidTagSentRepresentingName, PidTagSentRepresentingSmtpAddress, PidTagSentRepresentingEmailAddress);
        EmailAddress? sender = Person(properties, PidTagSenderName, PidTagSenderSmtpAddress, PidTagSenderEmailAddress);
        EmailAddress? from = representing ?? sender;
        email.From = from is null ? [] : [from];
        email.Sender = representing is not null && sender is not null && !sender.Address.Equals(representing.Address, StringComparison.OrdinalIgnoreCase) ? sender : null;
        Recipients(properties, email);

        // The Internet headers a received message keeps: its fields, Reply-To, and the date with the sender's offset.
        if (properties.String(PidTagTransportMessageHeaders) is { Length: > 0 } headers)
        {
            Headers(headers, email);
        }

        Body(properties, email);
        Attachments(properties, email, depth);
        Smime(email, depth);
        email.Appointment = Calendar(properties, email);
        return email;
    }

    /// <summary>
    /// An S/MIME item ([MS-OXOSMIME]): IPM.Note.SMIME.MultipartSigned keeps the whole multipart/signed entity as its one
    /// attachment, IPM.Note.SMIME the opaque signed or encrypted CMS file (smime.p7m). Either is read as an EML message's
    /// body would be, and its body and attachments stand in for the item's.
    /// </summary>
    private void Smime(EmailMessage email, int depth)
    {
        if (email.MessageClass is not { } messageClass || !messageClass.StartsWith("IPM.Note.SMIME", StringComparison.OrdinalIgnoreCase)
            || email.Attachments.Count != 1)
        {
            return;
        }

        EmailAttachment attachment = email.Attachments[0];
        bool signed = messageClass.Equals("IPM.Note.SMIME.MultipartSigned", StringComparison.OrdinalIgnoreCase);
        if (EmailReader.ReadSmime(attachment.Data.ToArray(), multipartSigned: signed, limits, depth) is not { } inner)
        {
            return;
        }

        if (inner.HtmlBody is not null || inner.TextBody is not null || inner.RtfBody is not null)
        {
            email.HtmlBody = inner.HtmlBody;
            email.TextBody = inner.TextBody;
            email.RtfBody = inner.RtfBody;
            email.BaseUri = inner.BaseUri;
            email.HtmlFromEnriched = inner.HtmlFromEnriched;
            email.Resources = inner.Resources;
        }

        email.Attachments = inner.Attachments;
        email.Signatures = inner.Signatures;
        email.IsEncrypted = inner.IsEncrypted;
    }

    private static EmailAddress? Person(MsgProperties properties, ushort name, ushort smtp, ushort address)
    {
        string? display = Short(properties.String(name)) is { } n ? EmailReader.Clean(n) : null;
        string? mail = Short(properties.String(smtp)) is { Length: > 0 } s ? s
            : Short(properties.String(address)) is { Length: > 0 } a ? a : null;
        if (display is null or "" && mail is null)
        {
            return null;
        }

        mail ??= "";
        return new EmailAddress(string.IsNullOrEmpty(display) || display.Equals(mail, StringComparison.OrdinalIgnoreCase) ? null : display, mail.Trim());
    }

    /// <summary>A name or address, cut to <see cref="MaxNameLength"/> characters: each recipient and sender keeps its own.</summary>
    private static string? Short(string? text) => text?.Length > MaxNameLength ? text[..MaxNameLength] : text;

    /// <summary>
    /// The recipient storages ([MS-OXMSG] 2.2.1): To, Cc or Bcc by PidTagRecipientType. The header block shows them as Outlook
    /// does, from the item's display strings when it has them.
    /// </summary>
    private void Recipients(MsgProperties message, EmailMessage email)
    {
        List<EmailAddress> to = [], cc = [], bcc = [];
        foreach (CompoundFileEntry storage in message.Storages("__recip_version1.0_#"))
        {
            MsgProperties recipient = MsgProperties.Read(file, storage.Path, 8, ReadStream);
            recipient.Ansi = message.Ansi;
            string? smtp = Short(recipient.String(PidTagSmtpAddress));
            string? address = Short(recipient.String(PidTagEmailAddress));
            string mail = smtp is { Length: > 0 } ? smtp : address ?? "";
            string? name = Short(recipient.String(PidTagDisplayName)) is { } n ? EmailReader.Clean(n) : null;
            EmailAddress person = new(string.IsNullOrEmpty(name) || name.Equals(mail, StringComparison.OrdinalIgnoreCase) ? null : name, mail.Trim());
            (recipient.Int(PidTagRecipientType) switch
            {
                2 => cc,
                3 => bcc,
                _ => to,
            }).Add(person);
        }

        email.To = to;
        email.Cc = cc;
        email.Bcc = bcc;
        email.ToText = Shown(message.String(PidTagDisplayTo), to);
        email.CcText = Shown(message.String(PidTagDisplayCc), cc);
        email.BccText = Shown(message.String(PidTagDisplayBcc), bcc);

        static string Shown(string? display, List<EmailAddress> people) =>
            display is not null ? EmailReader.Clean(display) : string.Join("; ", people.Select(p => p.Name ?? p.Address));
    }

    private void Headers(string headers, EmailMessage email)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(headers.TrimEnd() + "\r\n\r\n");
        try
        {
            using MimeMessage parsed = MimeInput.Parse(bytes, 0, bytes.Length, limits);
            email.Headers = [.. parsed.Headers.Select(h => new EmailHeader(h.Field, EmailReader.Clean(h.Value)))];
            email.ReplyTo = EmailReader.Addresses(parsed.ReplyTo);
            email.MessageId ??= parsed.MessageId is { Length: > 0 } id ? id : null;
            if (email.Date is { } submitted && parsed.Headers.Contains(HeaderId.Date) && parsed.Date != DateTimeOffset.MinValue
                && (parsed.Date - submitted).Duration() < TimeSpan.FromMinutes(5))
            {
                email.Date = submitted.ToOffset(parsed.Date.Offset);
            }
        }
        catch (DocumentException)
        {
            // Headers that do not parse are left out; the item's own properties stand.
        }
    }

    /// <summary>
    /// The body: PidTagHtml; else the RTF body, decompressed ([MS-OXRTFCP]) and unwrapped to HTML or text when Outlook wrapped
    /// them, or kept as RTF; else PidTagBody. Text wrapped in RTF is read from the RTF, which keeps each font's code page where
    /// an ANSI file's PidTagBody has lost what the file's code page cannot hold; a plain-text item (PidTagNativeBody 1) whose RTF
    /// is RTF of its own is read from PidTagBody.
    /// </summary>
    private void Body(MsgProperties properties, EmailMessage email)
    {
        string? text = properties.String(PidTagBody);
        if (properties.Binary(PidTagHtml) is { } html)
        {
            email.HtmlBody = HtmlText(html, properties.Int(PidTagInternetCodepage));
            email.TextBody = text;
            return;
        }

        if (properties.String(PidTagHtml) is { } htmlText)
        {
            email.HtmlBody = htmlText;
            email.TextBody = text;
            return;
        }

        if (properties.Binary(PidTagRtfCompressed) is { Length: > 0 } compressed)
        {
            try
            {
                byte[] rtf = CompressedRtf.Decompress(compressed, limits.MaxPartSize);
                Count(rtf.Length);
                switch (RtfUnwrap.Kind(rtf))
                {
                    case RtfBodyKind.Html:
                        email.HtmlBody = RtfUnwrap.Unwrap(rtf, html: true, limits);
                        email.TextBody = text;
                        return;
                    case RtfBodyKind.Text:
                        email.TextBody = RtfUnwrap.Unwrap(rtf, html: false, limits);
                        return;
                    case RtfBodyKind.Rtf when properties.Int(PidTagNativeBody) == 1 && text is not null:
                        email.TextBody = text;
                        return;
                    default:
                        email.RtfBody = rtf;
                        email.TextBody = text;
                        return;
                }
            }
            catch (DocumentException) when (text is not null)
            {
                // A damaged RTF body: the plain text Outlook keeps beside it is shown instead.
            }
        }

        email.TextBody = text;
    }

    /// <summary>
    /// PidTagHtml's bytes as text: in the item's Internet code page; without one, UTF-8 when the bytes are valid UTF-8, else the
    /// page's own meta charset, else windows-1252.
    /// </summary>
    private static string HtmlText(byte[] bytes, int? codePage)
    {
        if (codePage is int page && MimeInput.CodePage(MsgProperties.Windows(page)) is { } encoding)
        {
            return Bom(encoding.GetString(bytes));
        }

        if (Utf8.IsValid(bytes))
        {
            return Bom(Encoding.UTF8.GetString(bytes));
        }

        if (MetaCharset().Match(Encoding.Latin1.GetString(bytes, 0, Math.Min(bytes.Length, 4096))) is { Success: true } meta
            && MimeInput.Charset(meta.Groups[1].Value) is { } declared)
        {
            return declared.GetString(bytes);
        }

        return (MimeInput.CodePage(1252) ?? Encoding.Latin1).GetString(bytes);

        static string Bom(string text) => text.StartsWith('﻿') ? text[1..] : text;
    }

    [GeneratedRegex("""charset\s*=\s*["']?([A-Za-z0-9_.:-]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex MetaCharset();

    /// <summary>
    /// The attachment storages ([MS-OXMSG] 2.2.2): a file by value, an embedded message (read as a message, its bytes an MSG
    /// file of its own), an OLE object (its storage as a compound file) or a file by reference (named, without data). Those the
    /// HTML body links to by cid: or Content-Location are the body's pictures, not attachments.
    /// </summary>
    private void Attachments(MsgProperties message, EmailMessage email, int depth)
    {
        List<EmailAttachment> attachments = [], resources = [];
        foreach (CompoundFileEntry storage in message.Storages("__attach_version1.0_#"))
        {
            MsgProperties attachment = MsgProperties.Read(file, storage.Path, 8, ReadStream);
            attachment.Ansi = message.Ansi;
            string? contentId = attachment.String(PidTagAttachContentId)?.Trim().TrimStart('<').TrimEnd('>') is { Length: > 0 } cid ? cid : null;
            string? location = attachment.String(PidTagAttachContentLocation)?.Trim() is { Length: > 0 } l ? l : null;
            string? fileName = attachment.String(PidTagAttachLongFilename) ?? attachment.String(PidTagAttachFilename);
            string? display = attachment.String(PidTagDisplayName);
            byte[]? rendering = attachment.Binary(PidTagAttachRendering) is { Length: > 0 and <= MaxRendering } icon ? icon : null;
            int position = attachment.Int(PidTagRenderingPosition) ?? -1;
            bool hidden = attachment.Int(PidTagAttachmentHidden) is int flag && flag != 0;
            string type = attachment.String(PidTagAttachMimeTag)?.Trim().ToLowerInvariant() is { Length: > 0 } mime ? mime : "application/octet-stream";
            EmailAttachment result;
            switch (attachment.Int(PidTagAttachMethod) ?? 1)
            {
                case 5 when attachment.Object(PidTagAttachDataBinary) is { } embedded:
                    {
                        EmailMessage inner = Message(embedded.Path, 24, depth + 1);

                        // Its file is written only when asked for. Its streams count here all the same, at each level: what
                        // reads every attachment at every level then holds no more than the limit.
                        CountStorage(embedded);

                        string name = Name(display ?? inner.Subject, "message");
                        result = new EmailAttachment(name, "application/vnd.ms-outlook", () => StorageFile(embedded, message: true)) { Message = inner, ContentId = contentId, ContentLocation = location, Rendering = rendering, RenderingPosition = position, Hidden = hidden };
                        break;
                    }

                case 6 when attachment.Object(PidTagAttachDataBinary) is { } ole:
                    result = new EmailAttachment(Name(display ?? fileName, "object"), type, StorageFile(ole, message: false)) { ContentId = contentId, ContentLocation = location, Rendering = rendering, RenderingPosition = position, Hidden = hidden };
                    break;

                default:
                    {
                        byte[] data = attachment.Binary(PidTagAttachDataBinary) ?? [];
                        result = new EmailAttachment(Name(fileName ?? display, "attachment"), type, data) { ContentId = contentId, ContentLocation = location, Rendering = rendering, RenderingPosition = position, Hidden = hidden };
                        break;
                    }
            }

            if (email.HtmlBody is { } html && Linked(html, contentId, location))
            {
                resources.Add(result);
            }
            else
            {
                attachments.Add(result);
            }
        }

        email.Attachments = attachments;
        email.Resources = resources;

        static string Name(string? name, string fallback) => name is not null && EmailReader.Clean(name) is { Length: > 0 } clean ? clean : fallback;
    }

    private static bool Linked(string html, string? contentId, string? location) =>
        (contentId is not null && (html.Contains("cid:" + contentId, StringComparison.OrdinalIgnoreCase)
            || html.Contains("cid:" + Uri.EscapeDataString(contentId), StringComparison.OrdinalIgnoreCase)))
        || (location is not null && html.Contains(location, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A storage as a compound file of its own: an embedded message as an MSG file (its property header widened to a top-level
    /// message's, with the file's named-property map), an OLE object as it is.
    /// </summary>
    private byte[] StorageFile(CompoundFileEntry storage, bool message)
    {
        lock (writing)
        {
            return Write(storage, message);
        }
    }

    private byte[] Write(CompoundFileEntry storage, bool message)
    {
        string prefix = storage.Path + "/";
        List<(string Path, byte[] Data)> streams = [];
        foreach (CompoundFileEntry entry in file.Entries)
        {
            if (entry.Type == CompoundFileEntryType.Stream && entry.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                string path = entry.Path[prefix.Length..];
                // An embedded message's streams were counted when it was read; an OLE object's are counted here.
                byte[] data = message ? file.ReadStream(entry) : ReadStream(entry);
                if (message && path.Equals(Properties, StringComparison.OrdinalIgnoreCase) && data.Length >= 24)
                {
                    data = [.. data.AsSpan(0, 24), .. new byte[8], .. data.AsSpan(24)];
                }

                streams.Add((path, data));
            }
        }

        if (message)
        {
            foreach (CompoundFileEntry entry in file.Entries)
            {
                if (entry.Type == CompoundFileEntryType.Stream && entry.Path.StartsWith(NameStorage + "/", StringComparison.OrdinalIgnoreCase))
                {
                    streams.Add((entry.Path, file.ReadStream(entry)));
                }
            }
        }

        // A damaged directory can hold names a compound file may not (empty, too long, or with the path separator in them) and
        // the same path twice; those streams are left out.
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        streams.RemoveAll(s => !seen.Add(s.Path) || s.Path.Split('/').Any(name => name.Length is 0 or > 31));
        using MemoryStream output = new();
        CompoundFileWriter.Write(output, streams);
        return output.ToArray();
    }

    /// <summary>The appointment of a calendar item or meeting message ([MS-OXOCAL]), or null for another item.</summary>
    private EmailAppointment? Calendar(MsgProperties properties, EmailMessage email)
    {
        if (email.MessageClass is not { } messageClass
            || !(messageClass.StartsWith("IPM.Appointment", StringComparison.OrdinalIgnoreCase) || messageClass.StartsWith("IPM.Schedule.Meeting", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        string? String(uint id) => Named(Appointment, id) is ushort property ? properties.String(property) : null;
        int? Int(uint id) => Named(Appointment, id) is ushort property ? properties.Int(property) : null;
        DateTimeOffset? Time(uint id) => Named(Appointment, id) is ushort property ? properties.Time(property) : null;
        bool recurring = Int(PidLidRecurring) is int r && r != 0;
        return new EmailAppointment
        {
            Start = Time(PidLidAppointmentStartWhole),
            End = Time(PidLidAppointmentEndWhole),
            Location = String(PidLidLocation) is { } location ? EmailReader.Clean(location) : null,
            IsAllDay = Int(PidLidAppointmentSubType) is int allDay && allDay != 0,
            IsMeeting = ((Int(PidLidAppointmentStateFlags) ?? 0) & 1) != 0 || messageClass.StartsWith("IPM.Schedule.Meeting", StringComparison.OrdinalIgnoreCase),
            Recurrence = recurring && String(PidLidRecurrencePattern) is { Length: > 0 } pattern ? pattern : null,
            Frequency = !recurring ? EmailRecurrence.None
                : (Named(Appointment, PidLidAppointmentRecur) is ushort recur ? properties.Binary(recur) : null) is { Length: >= 6 } blob
                    ? Frequency(BinaryPrimitives.ReadUInt16LittleEndian(blob.AsSpan(4))) : EmailRecurrence.None,
            ShowTimeAs = Int(PidLidBusyStatus) is int busy and >= 0 and <= 4 ? (EmailBusyStatus)busy : EmailBusyStatus.Busy,
            MeetingStatus = Int(PidLidResponseStatus) is int status and >= 0 and <= 5 ? (EmailMeetingStatus)status : EmailMeetingStatus.None,
            Organizer = properties.String(PidTagSentRepresentingName) is { Length: > 0 } organizer ? EmailReader.Clean(organizer)
                : properties.String(PidTagSenderName) is { Length: > 0 } senderName ? EmailReader.Clean(senderName) : null,
        };
    }

    /// <summary>A recurrence pattern's RecurFrequency ([MS-OXOCAL] 2.2.1.44.1).</summary>
    private static EmailRecurrence Frequency(ushort frequency) => frequency switch
    {
        0x200A => EmailRecurrence.Daily,
        0x200B => EmailRecurrence.Weekly,
        0x200C => EmailRecurrence.Monthly,
        0x200D => EmailRecurrence.Yearly,
        _ => EmailRecurrence.None,
    };

    /// <summary>A stream's bytes, counted toward the limit the first time it is read.</summary>
    private byte[] ReadStream(CompoundFileEntry entry)
    {
        byte[] data = file.ReadStream(entry);
        if (counted.Add(entry))
        {
            Count(data.Length);
        }

        return data;
    }

    /// <summary>Counts every stream under a storage, without reading them: the size of its file, about.</summary>
    private void CountStorage(CompoundFileEntry storage)
    {
        string prefix = storage.Path + "/";
        foreach (CompoundFileEntry entry in file.Entries)
        {
            if (entry.Type == CompoundFileEntryType.Stream && entry.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                if (entry.Size > limits.MaxPartSize)
                {
                    throw new DocumentLimitException($"The compound file's stream \"{entry.Path}\" is {entry.Size} bytes, more than the limit of {limits.MaxPartSize}.");
                }

                // Counted now, so not again when the message's properties are read.
                counted.Add(entry);
                Count(entry.Size);
            }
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
}
