# E-mail (EML)

E-mail messages come from the add-on package Egap.Documents.Email: `.eml` files (RFC 5322 messages with MIME, as Outlook,
Thunderbird and most mail programs save them), Apple Mail's `.emlx` and Outlook's `.msg` files (see
[Outlook MSG files](#outlook-msg-files)). A message is read into an `EmailMessage`, its
fields, bodies and attachments, and laid out as a document that prints like a message printed from classic Outlook, so it
converts to PDF, DOCX or any other format Egap writes. Messages are read, not written.

```sh
dotnet add package Egap.Documents.Email
```

The methods are on `EmailFormat`, in namespace `Egap.Documents`: `Load` and `ReadMessage`, `ToDocument` for a message
already read, and `LoadEml` and `LoadMsg` on `Document`. `EmailFormat.Register()` at startup lets `Document.Load` read
`.eml`, `.emlx` and `.msg` files too; it registers HTML, MHTML and EPUB as `HtmlFormat.Register()` does, since message bodies are HTML.

```csharp
using Egap.Documents;
using Egap.Documents.Pdf;

EmailFormat.Register();                                          // once at startup
Document message = Document.Load("order-confirmation.eml");
message.ToPdf().Save("order-confirmation.pdf");
```

## The message

`EmailFormat.ReadMessage` gives the message itself, read only. Its addresses are `EmailAddress` records, a display name
(or null) and an address, with encoded words (RFC 2047) decoded in any charset .NET or its code pages know:

```csharp
using Egap.Documents;

EmailMessage mail = EmailFormat.ReadMessage("order-confirmation.eml");
Console.WriteLine($"{mail.From[0]} wrote \"{mail.Subject}\" on {mail.Date:d}");
foreach (EmailAddress to in mail.To)
{
    Console.WriteLine(to.Name ?? to.Address);
}

string? listId = mail.GetHeader("List-Id");                      // any header by name, decoded
foreach (EmailAttachment attachment in mail.Attachments)
{
    Console.WriteLine($"{attachment.FileName} ({attachment.ContentType}, {attachment.Size} bytes)");
    if (attachment.Message is { } attached)                       // a message/rfc822 part, read the same way
    {
        Console.WriteLine($"  a message: {attached.Subject}");
    }
}
```

| Member | Holds |
| --- | --- |
| `Headers`, `GetHeader` | Every header line in order, decoded; the first header of a name |
| `From`, `Sender`, `ReplyTo`, `To`, `Cc`, `Bcc` | The addresses, groups flattened to their members |
| `Date`, `Subject`, `MessageId` | As the message gives them; null when it has none |
| `Importance` | `High` or `Low` from `Importance`, `X-Priority`, `X-MSMail-Priority` or `Priority`; else `Normal` |
| `HtmlBody`, `TextBody` | The HTML body and the plain text one, either or both; format=flowed text (RFC 3676) joined into its paragraphs; text/enriched as HTML |
| `Attachments` | Every part that is not the body or a picture the HTML body shows: its file name (RFC 2231 names decoded), media type, size, `Content-ID`, decoded data, and for an attached message the message |

The body is the part a mail program shows. Of a `multipart/alternative`, that is the richest alternative it can show, the
last of HTML, plain text and enriched text; a `multipart/related` part's root, with the pictures it links to by `cid:` URL
or by `Content-Location`; and the first such body of a `multipart/mixed`, the other parts being attachments. A text part
whose charset is missing is read as UTF-8 when it is valid UTF-8, then by an HTML body's own `<meta charset>`, and else as
Windows-1252.

## The document

The document starts with a header block in the shape of classic Outlook's memo print: the sender's name in large bold
type over a thick rule, then a row each for From, Sent, To, Cc, Subject and Attachments, the label in bold. Recipients
are shown by display name, or by address where there is none, and a group by its name ("Team: Carol; Dave"); a High or
Low importance gets a row after the subject. The body follows. An HTML body goes through the [HTML](html.md) reader as it
is, except that the conditional comments Outlook alone reads (`<!--[if mso]>`) are left out, as other mail programs do;
plain text is set one line per paragraph in Calibri 11 pt, right to left where a line starts in Hebrew or Arabic script.
The document's title is the subject and its author the sender.

```csharp
using System.Globalization;
using Egap.Documents;

Document printed = EmailFormat.Load("order-confirmation.eml", new EmailLoadOptions
{
    Culture = CultureInfo.GetCultureInfo("nb-NO"),                  // Sent: tirsdag 1. desember 2026 11:15
    TimeZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Oslo"),
    AttachmentSizes = true,                                          // report.pdf (24 KB)
});
```

| Option | Default | Does |
| --- | --- | --- |
| `IncludeHeader` | true | Starts the document with the header block; false gives the body alone |
| `Culture` | the current culture | Writes the Sent row as its long date and short time |
| `TimeZone` | the computer's | Shows the Sent time in this zone |
| `Attachments` | `List` | `List` names the attachments in the header block, attached messages by subject; `None` leaves them out |
| `AttachmentSizes` | false | Writes each listed attachment's size after its name |
| `ResourceResolver` | none | Fetches what the HTML body links to outside the message, such as remote pictures; nothing is fetched without it |
| `Limits` | `DocumentLimits` defaults | Bounds the message: its size (`MaxTotalSize`), the largest part (`MaxPartSize`), how many parts (`MaxEntries`) and how deep parts and attached messages nest (`MaxDepth`) |

The egap command-line tool reads messages too: `egap convert message.eml -o message.pdf`, `egap text message.msg` and
`egap info message.msg`. It writes the Sent date in the invariant culture, since it runs without culture data.

## Telling a message apart

`Document.Identify` reports `Eml` for a `.eml` or `.emlx` file, and for text that starts with header lines naming a
sender (`From:`) and at least one of `To:`, `Cc:`, `Date:`, `Message-ID:`, `Received:` or `Return-Path:`, after an EMLX
file's length line where there is one. A web archive saved by Chromium (`From: <Saved by Blink>`) stays `Mhtml`.
A compound file (the container Office's binary files use) with a `__properties_version1.0` stream at its root, or any
file named `.msg`, is `Msg`.

## Outlook MSG files

Outlook saves a message, a calendar item or a meeting request as an MSG file ([MS-OXMSG]): its properties in a compound
file. `ReadMessage`, `Load` and `Document.LoadMsg` read them into the same `EmailMessage` and the same document as an EML
message, Unicode files and older ANSI ones alike (8-bit strings in the message's code page):

```csharp
using Egap.Documents;

EmailMessage item = EmailFormat.ReadMessage("meeting.msg");      // the same model as for .eml
Console.WriteLine(item.MessageClass);                            // IPM.Note, IPM.Appointment, IPM.Schedule.Meeting.Request ...
if (item.Appointment is { } appointment)
{
    Console.WriteLine($"{appointment.Start:g} to {appointment.End:g} in {appointment.Location}");
    Console.WriteLine($"{appointment.Frequency}, shown as {appointment.ShowTimeAs}, {appointment.MeetingStatus}");
}

Document printed = Document.LoadMsg("meeting.msg");              // header rows as Outlook prints a meeting
```

- Senders and recipients come from the sent-representing and sender properties and the recipient table, To, Cc and Bcc by
  their recipient type. A message Outlook received keeps its transport headers, which give `Headers`, `ReplyTo` and the
  sender's UTC offset on `Date`.
- The body is the HTML one when the file has one. Else it is the compressed RTF body ([MS-OXRTFCP], its CRC checked and its
  size bounded by `Limits.MaxPartSize`): HTML or plain text that Outlook wrapped in RTF ([MS-OXRTFEX]) is taken back out,
  and RTF written as RTF goes through the [RTF](rtf.md) reader. Else it is the plain text body.
- Attachments are files, attached messages (read as messages, with `Message` set and the data an MSG file of their own)
  and OLE objects (their storage as a compound file). Pictures the HTML body shows by `cid:` are its pictures, not
  attachments.
- A calendar item (`IPM.Appointment`) or meeting message (`IPM.Schedule.Meeting.*`) has an `EmailAppointment`: start and
  end, location, all-day, whether it is a meeting, its recurrence and Outlook's description of it, how the time shows and
  the meeting's status ([MS-OXOCAL]). Its header block has the rows Outlook prints for one: Subject, Location, Start, End,
  Show Time As (when not Busy), Recurrence and Recurrence Pattern, Meeting Status, Organizer and Importance.

An item whose body is RTF of its own gets no Attachments row, as Outlook draws those attachments in the body instead;
they are still on `EmailMessage.Attachments`.
