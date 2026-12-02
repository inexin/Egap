# Egap.Documents.Email: guide for coding agents

Egap.Documents.Email is the e-mail add-on for Egap.Documents: EML messages (RFC 5322 with MIME) and Apple Mail's EMLX read
into a read-only `EmailMessage` (fields, HTML and text bodies, attachments, attached messages) and laid out as a document
with a header block like classic Outlook's memo print, so a message converts to PDF, DOCX or any format Egap writes.
Messages are read, not written. Parsing is MimeKitLite's; HTML bodies go through Egap.Documents.Html.

Namespaces: `Egap.Documents` (`EmailFormat`, `EmailMessage`, `EmailLoadOptions` and the rest), and `Egap.Documents.Pdf` for
`ToPdf`.

{{shared}}

## Entry points

- `EmailFormat.Register()` once at startup: `Document.Load` and `Document.Identify` users then read `.eml` and `.emlx`. It
  also registers HTML, MHTML and EPUB. Calling `EmailFormat` or `Document.LoadEml` directly needs no registration.
- `EmailFormat.ReadMessage(path | stream | bytes)`: the message model. `From`, `Sender`, `ReplyTo`, `To`, `Cc` and `Bcc`
  are `EmailAddress(Name, Address)` records; `Date`, `Subject`, `MessageId`, `Importance`, `HtmlBody`, `TextBody`,
  `Attachments` (`FileName`, `ContentType`, `Size`, `ContentId`, `Data`, and `Message` for an attached message) and
  `GetHeader(name)`.
- `EmailFormat.Load(path | stream | bytes, EmailLoadOptions)`, `Document.LoadEml(path)` and
  `EmailFormat.ToDocument(message, options)`: the message as a document. `IncludeHeader`, `Culture` and `TimeZone` (the
  Sent row), `Attachments` (`List` or `None`), `AttachmentSizes`, `ResourceResolver` and `Limits` are the options.
- The egap tool: `egap convert message.eml out.pdf`, `egap text message.eml`, `egap info message.eml`.

## Samples

A message to PDF:

{{snippet formats/email.md#E-mail (EML)}}

Read the fields and attachments:

{{snippet formats/email.md#The message}}

The Sent date in a chosen culture and time zone, with attachment sizes:

{{snippet formats/email.md#The document}}

## Common mistakes

- `Document.Load("mail.eml")` before `EmailFormat.Register()`: it throws a `NotSupportedException` that names this
  package. `Document.Identify` reports `Eml` without it.
- Saving an attachment under `attachment.FileName` as it is. The name is the sender's text; take `Path.GetFileName` of it
  and check it before writing a file.
- Expecting remote pictures in an HTML body. Nothing outside the message is fetched unless
  `EmailLoadOptions.ResourceResolver` returns the bytes; `cid:` pictures the message holds need no resolver.
- Expecting the Sent row in the invariant culture. It is written in `EmailLoadOptions.Culture`, the current culture by
  default, and in the computer's time zone unless `TimeZone` is set; pass both for output that does not depend on the
  machine. The egap tool always writes the invariant culture.
- Expecting `.msg` files to load. `DocumentFormatKind.Msg` is reserved; Outlook's MSG files are not read yet.
- Looking for attachments inside the document. Stage one lists their names in the header block only; their bytes are on
  `EmailMessage.Attachments`.
