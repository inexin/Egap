using System.Globalization;
using System.Net;
using System.Text;

using Egami.Pixels;

namespace Egap.Documents.Email;

/// <summary>
/// An <see cref="EmailMessage"/> laid out as a document, as a mail reader prints it: a header block in the shape of Outlook's
/// memo style (the sender's name in large bold type over a thick rule, then bold labels with their values), then the body as a
/// browser lays it out, through Egap.Documents.Html. A plain-text body is laid out as Outlook shows one: in Calibri 11 pt,
/// each line kept, right-to-left lines set right to left.
/// </summary>
internal static class EmailDocument
{
    /// <summary>Where relative links in a body without a base address are read against, so they can match the message's parts.</summary>
    private static readonly Uri Inside = new("file:///egap-message/");

    /// <summary>The width of the header block's label column, in points.</summary>
    private const double LabelWidth = 120;

    private const string HeaderFont = "Calibri";

    public static Document Build(EmailMessage message, EmailLoadOptions options, out IReadOnlyList<ConversionWarning> warnings) =>
        Build(message, options, 0, new AttachmentPages.Budget(), out warnings);

    /// <summary>The document of a message drawn <paramref name="depth"/> attached messages deep (0 for the message itself).</summary>
    public static Document Build(EmailMessage message, EmailLoadOptions options, int depth, AttachmentPages.Budget budget,
        out IReadOnlyList<ConversionWarning> warnings)
    {
        Document document = Body(message, options, out IReadOnlyList<ConversionWarning> bodyWarnings);
        document.Properties.Title = message.Subject;
        document.Properties.Author = message.From is [var from, ..] ? from.Name ?? from.Address : null;
        if (options.IncludeHeader)
        {
            Header(document, message, options);
        }

        // Outlook prints a message with half-inch margins (its memo style's page setup), whatever the body's format says: an
        // RTF body's own margins or an HTML page's.
        foreach (Section section in document.Sections)
        {
            section.PageSetup.MarginTop = section.PageSetup.MarginBottom = PrintMargin;
            section.PageSetup.MarginLeft = section.PageSetup.MarginRight = PrintMargin;
        }

        if (!options.Attachments.HasFlag(EmailAttachmentOptions.Draw) && !options.Attachments.HasFlag(EmailAttachmentOptions.Embed) && !message.IsEncrypted)
        {
            warnings = bodyWarnings;
            return document;
        }

        WarningCollector collected = new();
        foreach (ConversionWarning warning in bodyWarnings)
        {
            for (int i = 0; i < warning.Count; i++)
            {
                collected.Add(warning.Kind, warning.Message);
            }
        }

        if (message.IsEncrypted)
        {
            collected.Add(ConversionWarningKind.EncryptedContentDropped, "The message is encrypted with S/MIME, which Egap does not decrypt; what is encrypted is left out.");
        }

        if (options.Attachments.HasFlag(EmailAttachmentOptions.Draw))
        {
            AttachmentPages.Draw(document, message, options, depth, budget, collected);
        }

        // The message's own attachments are embedded; an attached message's travel inside its file.
        if (options.Attachments.HasFlag(EmailAttachmentOptions.Embed) && depth == 0)
        {
            foreach (EmailAttachment attachment in message.Attachments)
            {
                string name = Path.GetFileName(attachment.FileName.Replace('\\', '/')) is { Length: > 0 } file ? file : "attachment";
                if (attachment.Message is not null && Path.GetExtension(name).Length == 0)
                {
                    // An attached message is named by its subject; its file says what it is.
                    name += attachment.ContentType == "application/vnd.ms-outlook" ? ".msg" : ".eml";
                }

                document.Attachments.Add(new DocumentAttachment(name, attachment.Data)
                {
                    ContentType = attachment.ContentType,
                });
            }
        }

        warnings = collected.ToList();
        return document;
    }

    private static Document Body(EmailMessage message, EmailLoadOptions options, out IReadOnlyList<ConversionWarning> warnings)
    {
        // An MSG file's RTF body of its own goes through Egap's RTF reader.
        if (message.HtmlBody is null && message.RtfBody is { } rtf)
        {
            Document body = RtfFormat.Read(RtfAttachmentIcons.MarkPlaceholders(rtf), out warnings, new RtfLoadOptions { Limits = options.Limits });
            if (options.Attachments.HasFlag(EmailAttachmentOptions.List))
            {
                // Outlook shows a rich-text message's attachments in its text, in the order they stand there.
                RtfAttachmentIcons.Place(body, [.. message.Attachments.Where(a => !a.Hidden).OrderBy(a => a.RenderingPosition < 0 ? int.MaxValue : a.RenderingPosition)]);
            }
            else
            {
                RtfAttachmentIcons.Place(body, []);
            }

            return body;
        }

        string html = message.HtmlBody ?? (message.TextBody is { } text ? TextAsHtml(text) : "<html><body></body></html>");
        Uri baseUri = message.BaseUri ?? Inside;
        Dictionary<string, EmailAttachment> byId = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, EmailAttachment> byLocation = new(StringComparer.Ordinal);
        foreach (EmailAttachment resource in message.Resources)
        {
            if (resource.ContentId is { } id)
            {
                byId.TryAdd(id, resource);
            }

            if (resource.ContentLocation is { } location && Uri.TryCreate(baseUri, location, out Uri? absolute))
            {
                byLocation.TryAdd(Key(absolute), resource);
            }
        }

        Func<Uri, byte[]?>? outside = options.ResourceResolver;
        byte[]? Resolve(Uri uri)
        {
            if (uri.Scheme.Equals("cid", StringComparison.OrdinalIgnoreCase))
            {
                string id = Uri.UnescapeDataString(uri.OriginalString[4..]).Trim().TrimStart('<').TrimEnd('>');
                return byId.TryGetValue(id, out EmailAttachment? part) ? part.Data.ToArray() : null;
            }

            if (byLocation.TryGetValue(Key(uri), out EmailAttachment? found))
            {
                return found.Data.ToArray();
            }

            // The made-up base address is nobody's to fetch; anything else is the caller's, or nobody's.
            return Inside.IsBaseOf(uri) ? null : outside?.Invoke(uri);
        }

        return HtmlFormat.Parse(html, out warnings, new HtmlLoadOptions
        {
            BaseUri = baseUri,
            ResourceResolver = Resolve,
            Limits = options.Limits,
        });
    }

    private static string Key(Uri uri) => !uri.IsAbsoluteUri ? uri.OriginalString
        : uri.GetLeftPart(UriPartial.Query) is { Length: > 0 } left ? left : uri.AbsoluteUri.Split('#')[0];

    /// <summary>
    /// Plain text as HTML: each line a block of its own, so line breaks stay and long lines wrap, set right to left when its first
    /// strong character is Hebrew or Arabic script.
    /// </summary>
    internal static string TextAsHtml(string text)
    {
        StringBuilder html = new("<html><body style=\"margin: 0; font-family: Calibri, sans-serif; font-size: 11pt\">");
        foreach (string line in text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'))
        {
            html.Append(RightToLeft(line) ? "<div dir=\"rtl\" style=\"white-space: pre-wrap\">" : "<div style=\"white-space: pre-wrap\">");
            html.Append(line.Length == 0 ? "<br>" : WebUtility.HtmlEncode(line));
            html.Append("</div>");
        }

        return html.Append("</body></html>").ToString();
    }

    /// <summary>Whether the first strong character of the line is right to left (Unicode bidi classes R and AL, roughly).</summary>
    private static bool RightToLeft(string line)
    {
        foreach (char c in line)
        {
            if (c is >= '֐' and <= 'ࣿ' or >= 'יִ' and <= '﷿' or >= 'ﹰ' and <= '﻿')
            {
                return true;
            }

            if (char.IsLetter(c))
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>The header block, put before the body in the first section.</summary>
    private static void Header(Document document, EmailMessage message, EmailLoadOptions options)
    {
        if (document.Sections.Count == 0)
        {
            document.AddSection();
        }

        Body body = document.Sections[0].Body;
        List<Paragraph> block = [];
        string title = Title(message);
        if (message.Appointment is { } appointment && title.Length == 0)
        {
            title = appointment.Organizer ?? "";
        }

        Paragraph heading = new(document);
        heading.Format.SpaceBefore = 0;
        heading.Format.SpaceAfter = 6;
        heading.Format.BorderBottom = new Border(BorderStyle.Single, 3, DocumentColor.FromRgb(new Rgba8(0, 0, 0, 255)), 1);
        heading.AddRun(title, Format(bold: true, size: 16));
        block.Add(heading);

        foreach ((string label, string value) in Rows(message, options))
        {
            Paragraph row = new(document);
            row.Format.LeftIndent = LabelWidth;
            row.Format.FirstLineIndent = -LabelWidth;
            row.Format.TabStops = [new TabStop(LabelWidth)];
            row.Format.SpaceBefore = 0;
            row.Format.SpaceAfter = 0;
            if (label.Length == 0)
            {
                row.AddRun("", Format(bold: false, size: 11));
                block.Add(row);
                continue;
            }

            row.AddRun(label + ":", Format(bold: true, size: 11));
            row.Inlines.Add(new Tab(document));
            row.AddRun(value, Format(bold: false, size: 11));
            block.Add(row);
        }

        Paragraph gap = new(document);
        gap.Format.SpaceBefore = 0;
        gap.Format.SpaceAfter = 0;
        gap.AddRun("", Format(bold: false, size: 11));
        block.Add(gap);

        for (int i = 0; i < block.Count; i++)
        {
            body.Blocks.Insert(i, block[i]);
        }
    }

    /// <summary>The name over the rule: the sender's display name, else their address.</summary>
    private static string Title(EmailMessage message)
    {
        EmailAddress? from = message.From is [var first, ..] ? first : message.Sender;
        return from is null ? "" : from.Name ?? from.Address;
    }

    /// <summary>The header block's rows, in Outlook's order; a row whose value is empty is left out, as Outlook does.</summary>
    internal static List<(string Label, string Value)> Rows(EmailMessage message, EmailLoadOptions options)
    {
        if (message.Appointment is { } appointment)
        {
            return AppointmentRows(message, appointment, options);
        }

        List<(string, string)> rows = [];
        if (message.From.Count > 0)
        {
            rows.Add(("From", string.Join("; ", message.From)));
        }
        else if (message.Sender is { } sender)
        {
            rows.Add(("From", sender.ToString()));
        }

        if (message.Date is { } date)
        {
            rows.Add(("Sent", Sent(date, options)));
        }

        foreach ((string label, string value) in (ReadOnlySpan<(string, string)>)[("To", message.ToText), ("Cc", message.CcText), ("Bcc", message.BccText)])
        {
            if (value.Length > 0)
            {
                rows.Add((label, value));
            }
        }

        if (!string.IsNullOrEmpty(message.Subject))
        {
            rows.Add(("Subject", message.Subject));
        }

        if (message.Importance != EmailImportance.Normal)
        {
            rows.Add(("", "")); // Outlook leaves an empty row before Importance
            rows.Add(("Importance", message.Importance == EmailImportance.High ? "High" : "Low"));
        }

        if (options.Attachments.HasFlag(EmailAttachmentOptions.List) && message.Attachments.Count > 0 && message.RtfBody is null)
        {
            rows.Add(("Attachments", string.Join("; ", message.Attachments.Select(a => options.AttachmentSizes ? $"{a.FileName} ({Size(a.Size, options)})" : a.FileName))));
        }

        return rows;
    }

    /// <summary>
    /// A calendar item's or meeting message's rows, as Outlook's memo style prints them: subject and location, the start and
    /// end (with how the time shows when it is not busy), the recurrence, the meeting's status, the organizer; groups apart by
    /// an empty row.
    /// </summary>
    private static List<(string Label, string Value)> AppointmentRows(EmailMessage message, EmailAppointment appointment, EmailLoadOptions options)
    {
        List<(string, string)> rows = [];
        if (!string.IsNullOrEmpty(message.Subject))
        {
            rows.Add(("Subject", message.Subject));
        }

        if (!string.IsNullOrEmpty(appointment.Location))
        {
            rows.Add(("Location", appointment.Location));
        }

        rows.Add(("", ""));
        if (appointment.Start is { } start)
        {
            rows.Add(("Start", When(start, options)));
        }

        if (appointment.End is { } end)
        {
            rows.Add(("End", When(end, options)));
        }

        if (appointment.ShowTimeAs != EmailBusyStatus.Busy)
        {
            rows.Add(("Show Time As", appointment.ShowTimeAs switch
            {
                EmailBusyStatus.Free => "Free",
                EmailBusyStatus.Tentative => "Tentative",
                EmailBusyStatus.OutOfOffice => "Out of Office",
                _ => "Working Elsewhere",
            }));
        }

        rows.Add(("", ""));
        if (appointment.Recurrence is { } pattern)
        {
            rows.Add(("Recurrence", appointment.Frequency == EmailRecurrence.None ? "Recurring" : appointment.Frequency.ToString()));
            rows.Add(("Recurrence Pattern", pattern));
        }
        else
        {
            rows.Add(("Recurrence", "(none)"));
        }

        if (appointment.IsMeeting)
        {
            rows.Add(("", ""));
            rows.Add(("Meeting Status", appointment.MeetingStatus switch
            {
                EmailMeetingStatus.Organizer => "Meeting organizer",
                EmailMeetingStatus.Tentative => "Tentatively accepted",
                EmailMeetingStatus.Accepted => "Accepted",
                EmailMeetingStatus.Declined => "Declined",
                _ => "Not yet responded",
            }));
        }

        if (appointment.Organizer is { Length: > 0 } organizer)
        {
            rows.Add(("", ""));
            rows.Add(("Organizer", organizer));
        }

        if (message.Importance != EmailImportance.Normal)
        {
            rows.Add(("", ""));
            rows.Add(("Importance", message.Importance == EmailImportance.High ? "High" : "Low"));
        }

        if (options.Attachments.HasFlag(EmailAttachmentOptions.List) && message.Attachments.Count > 0 && message.RtfBody is null)
        {
            rows.Add(("Attachments", string.Join("; ", message.Attachments.Select(a => options.AttachmentSizes ? $"{a.FileName} ({Size(a.Size, options)})" : a.FileName))));
        }

        return rows;
    }

    /// <summary>The margins Outlook's memo style prints with, in points.</summary>
    private const double PrintMargin = 36;

    /// <summary>
    /// A calendar time as Outlook prints one: the short day name, the short date and the short time, in the chosen time zone (an
    /// all-day event's too, from midnight to midnight).
    /// </summary>
    internal static string When(DateTimeOffset date, EmailLoadOptions options)
    {
        CultureInfo culture = options.Culture ?? CultureInfo.CurrentCulture;
        DateTime local = TimeZoneInfo.ConvertTime(date, options.TimeZone ?? TimeZoneInfo.Local).DateTime;
        if (culture.Equals(CultureInfo.InvariantCulture))
        {
            return local.ToString(UsWhen, culture);
        }

        return local.ToString("ddd", culture) + " " + local.ToString("d", culture) + " " + local.ToString("t", culture);
    }

    // The invariant culture's dates are ISO-like ("Tuesday, 01 December 2026 11:15"), which no Outlook prints; with it, dates
    // are written as Outlook in US English writes them, whose day and month names the invariant culture shares. That is what
    // a program without culture data, such as the egap tool, gets.
    private const string UsSent = "dddd, MMMM d, yyyy h:mm tt", UsWhen = "ddd M/d/yyyy h:mm tt";

    /// <summary>
    /// The send date as a long date and a short time in the chosen culture and time zone; as US English writes them for the
    /// invariant culture.
    /// </summary>
    internal static string Sent(DateTimeOffset date, EmailLoadOptions options)
    {
        CultureInfo culture = options.Culture ?? CultureInfo.CurrentCulture;
        DateTime local = TimeZoneInfo.ConvertTime(date, options.TimeZone ?? TimeZoneInfo.Local).DateTime;
        return culture.Equals(CultureInfo.InvariantCulture)
            ? local.ToString(UsSent, culture)
            : local.ToString("D", culture) + " " + local.ToString("t", culture);
    }

    private static string Size(long bytes, EmailLoadOptions options)
    {
        CultureInfo culture = options.Culture ?? CultureInfo.CurrentCulture;
        return bytes < 1024 ? bytes.ToString(culture) + " B"
            : bytes < 1024 * 1024 ? Math.Ceiling(bytes / 1024.0).ToString(culture) + " KB"
            : (bytes / (1024.0 * 1024)).ToString("0.#", culture) + " MB";
    }

    private static RunFormat Format(bool bold, double size) => new()
    {
        Bold = bold,
        Size = size,
        FontAscii = HeaderFont,
        FontHighAnsi = HeaderFont,
        Color = DocumentColor.FromRgb(new Rgba8(0, 0, 0, 255)),
    };
}
