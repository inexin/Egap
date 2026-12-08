# Egap.Documents.Email: guide for coding agents

Egap.Documents.Email is the e-mail add-on for Egap.Documents: EML messages (RFC 5322 with MIME), Apple Mail's EMLX and
Outlook's MSG files (calendar items and meeting requests among them) read into a read-only `EmailMessage` (fields, HTML and text bodies, attachments, attached messages) and laid out as a document
with a header block like classic Outlook's memo print, so a message converts to PDF, DOCX or any format Egap writes.
Messages are read, not written. EML parsing is MimeKit.Core's; MSG files are read from their compound file by the package's own reader, compressed RTF
bodies decompressed and unwrapped. HTML bodies go through Egap.Documents.Html, RTF bodies through the RTF reader.

Namespaces: `Egap.Documents` (`EmailFormat`, `EmailMessage`, `EmailLoadOptions` and the rest), and `Egap.Documents.Pdf` for
`ToPdf`.

{{shared}}

## Entry points

- `EmailFormat.Register()` once at startup: `Document.Load` and `Document.Identify` users then read `.eml`, `.emlx` and `.msg`. It
  also registers HTML, MHTML and EPUB. Calling `EmailFormat` or `Document.LoadEml` directly needs no registration.
- `EmailFormat.ReadMessage(path | stream | bytes)`: the message model. `From`, `Sender`, `ReplyTo`, `To`, `Cc` and `Bcc`
  are `EmailAddress(Name, Address)` records; `Date`, `Subject`, `MessageId`, `Importance`, `HtmlBody`, `TextBody`,
  `Attachments` (`FileName`, `ContentType`, `Size`, `ContentId`, `Data`, and `Message` for an attached message),
  `Signatures` and `IsEncrypted` (S/MIME) and `GetHeader(name)`; for MSG files also `MessageClass` and, for calendar items, `Appointment` (`Start`, `End`, `Location`,
  `IsAllDay`, `IsMeeting`, `Frequency`, `Recurrence`, `ShowTimeAs`, `MeetingStatus`, `Organizer`).
- `EmailFormat.Load(path | stream | bytes, EmailLoadOptions)`, `Document.LoadEml(path)`, `Document.LoadMsg(path)` and
  `EmailFormat.ToDocument(message, options)`: the message as a document. `IncludeHeader`, `Culture` and `TimeZone` (the
  Sent row), `Attachments` (flags `List`, `Draw`, `Embed`, or `None`), `AttachmentSizes`, `ResourceResolver`, `ResourceResolverAsync` and `Limits` are the options. `EmailFormat.LoadAsync` calls
  the async resolver; every `Load` takes a `CancellationToken`.
- The egap tool: `egap convert message.eml -o out.pdf [--attachments list,draw,embed]`, `egap text message.msg`,
  `egap info message.msg`.
- Outlook's `winmail.dat` (TNEF) is opened through MimeKit's TNEF reader and S/MIME signed messages are unwrapped; nothing is
  decrypted and no signature is checked.

## Samples

A message to PDF:

{{snippet formats/email.md#E-mail (EML)}}

Read the fields and attachments:

{{snippet formats/email.md#The message}}

The Sent date in a chosen culture and time zone, with attachment sizes:

{{snippet formats/email.md#The document}}

Attachments drawn as pages and embedded in a PDF/A-3 file:

{{snippet formats/email.md#Attachments}}

The signers of an S/MIME message:

{{snippet formats/email.md#Signed and encrypted messages (S/MIME)}}

A meeting request's calendar fields from an MSG file:

{{snippet formats/email.md#Outlook MSG files}}

## Common mistakes

- `Document.Load("mail.eml")` before `EmailFormat.Register()`: it throws a `NotSupportedException` that names this
  package. `Document.Identify` reports `Eml` without it.
- Saving an attachment under `attachment.FileName` as it is. The name is the sender's text; take `Path.GetFileName` of it
  and check it before writing a file.
- Expecting remote pictures in an HTML body. Nothing outside the message is fetched unless
  `EmailLoadOptions.ResourceResolver` returns the bytes; `cid:` pictures the message holds need no resolver.
- Expecting the Sent row in the invariant culture. It is written in `EmailLoadOptions.Culture`, the current culture by
  default, and in the computer's time zone unless `TimeZone` is set; pass both for output that does not depend on the
  machine. With the invariant culture (as in the egap tool) it is written in US English, as Outlook writes it.
- Taking `Date` on a calendar item for the meeting's time. It is when the item was sent; the meeting's times are
  `Appointment.Start` and `End`, in UTC.
- Expecting an Attachments row for an MSG item whose body is RTF. Outlook draws those attachments in the body, so the
  header block leaves the row out; they are still on `EmailMessage.Attachments`.
- Looking for attachments inside the document by default. `List` only names them in the header block; add `Draw` for
  pages after the body and `Embed` for files in a PDF. Their bytes are always on `EmailMessage.Attachments`.
- Expecting embedded attachments in a PDF/A-1 or PDF/A-2 file. Only a plain PDF, PDF/A-3 and PDF/A-4f may carry them; the
  others drop them with a `LayoutWarningKind.AttachmentNotEmbedded` warning.
- Taking `EmailMessage.Signatures` as verified. They name the signers from the certificates; nothing is checked.
