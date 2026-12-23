# Egap.Documents.Email

E-mail for [Egap.Documents](https://www.nuget.org/packages/Egap.Documents): EML messages (RFC 5322 with MIME), Apple
Mail's EMLX and Outlook's MSG files read into a message model and into the document model, so a message converts to PDF, DOCX or any format Egap
writes. The document starts with a header block like Outlook's memo print (the sender's name over a rule, then From, Sent,
To, Cc, Subject and Attachments), followed by the HTML body, or else the plain text (format=flowed joined) or enriched text,
with its `cid:` pictures. Parsing is [MimeKit.Core](https://github.com/jstedfast/MimeKit)'s; fully managed and
MIT-licensed.

```csharp
using Egap.Documents;
using Egap.Documents.Pdf;

EmailFormat.Register();                                          // once at startup: Document.Load knows .eml, .emlx and .msg
Document message = Document.LoadEml("invoice.eml");
message.ToPdf().Save("invoice.pdf");

EmailMessage mail = EmailFormat.ReadMessage("invoice.eml");      // the fields, bodies and attachments
foreach (EmailAttachment attachment in mail.Attachments)
{
    File.WriteAllBytes(Path.Combine("attachments", Path.GetFileName(attachment.FileName)), attachment.Data.ToArray());
}
```

Guide: [E-mail (EML)](https://github.com/inexin/Egap/blob/main/docs/articles/formats/email.md). Source and release notes:
[github.com/inexin/Egap](https://github.com/inexin/Egap).
