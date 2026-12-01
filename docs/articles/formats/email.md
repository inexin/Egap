# E-mail (EML)

E-mail messages come from the add-on package Egap.Documents.Email: `.eml` files (RFC 5322 messages with MIME, as Outlook,
Thunderbird and most mail programs save them) and Apple Mail's `.emlx`. A message is read into an `EmailMessage`, its
fields, bodies and attachments, and laid out as a document that prints like a message printed from classic Outlook, so it
converts to PDF, DOCX or any other format Egap writes. Messages are read, not written.

```sh
dotnet add package Egap.Documents.Email
```

The methods are on `EmailFormat`, in namespace `Egap.Documents`: `Load` and `ReadMessage`, `ToDocument` for a message
already read, and `LoadEml` on `Document`. `EmailFormat.Register()` at startup lets `Document.Load` read `.eml` and
`.emlx` files too; it registers HTML, MHTML and EPUB as `HtmlFormat.Register()` does, since message bodies are HTML.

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

The egap command-line tool reads messages too: `egap convert message.eml message.pdf`, `egap text message.eml` and
`egap info message.eml`. It writes the Sent date in the invariant culture, since it runs without culture data.

## Telling a message apart

`Document.Identify` reports `Eml` for a `.eml` or `.emlx` file, and for text that starts with header lines naming a
sender (`From:`) and at least one of `To:`, `Cc:`, `Date:`, `Message-ID:`, `Received:` or `Return-Path:`, after an EMLX
file's length line where there is one. A web archive saved by Chromium (`From: <Saved by Blink>`) stays `Mhtml`.
`DocumentFormatKind.Msg` is reserved for Outlook's `.msg` files, which this package does not read yet.
