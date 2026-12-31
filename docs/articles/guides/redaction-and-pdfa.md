# Redaction and PDF/A

## Redaction

Redaction removes the covered text, paths and image pixels from the file for real, then rewrites the whole file so nothing
is left in older revisions. What goes with them:

- the original images and forms, unless something else still draws them;
- the words that repeat the covered content (`/ActualText`, `/Alt` and `/E`) on its marked content and structure elements,
  and the titles (`/T`) of those elements;
- the pronunciation (`/Phoneme`) and associated files (`/AF`) of that marked content, those elements and the elements above
  them;
- what a soft mask's group draws under an area. A mask whose group cannot be redacted is left empty;
- a covered form field with its value, when no other widget shows it;
- the thumbnail and private application data of each redacted page;
- the editable copy of the document that a [hybrid PDF](pdf-export-and-conversion.md) from Egap.Documents carries.
  Other attachments stay. A PDF/A-4f file left without an attachment then claims PDF/A-4.

A covered form or tiling pattern's cell that cannot be read is removed or emptied, as a covered image that cannot be decoded
is, and so is one over a read limit. A form or cell drawn again and again past the limit on reading it again goes too. The
document's warnings say so when a read limit is why something went: raise the limit and redact the original again to keep
the rest of it. A tiling pattern repeats its cell, so what an area covers in an image there is gone
from every tile that paint shows.

```csharp
using Egap.Pdf;

using PdfDocument pdf = PdfDocument.Open("report.pdf");
pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(72, 700, 300, 714)));
pdf.ApplyRedactions();                                            // covered text, paths and pixels removed for real
pdf.Save("redacted.pdf");
```

A signature or timestamp is added to the saved file, not to the document it was redacted or sanitized in: an update would
keep the original bytes. Open `redacted.pdf` and sign that.

`RedactText` finds a phrase or a regular expression and redacts every match in one call; `MarkRedactions` only adds the
marks, so they can be checked in a viewer before `ApplyRedactions`. `ReplaceText` swaps one text for another in its place,
in the same font and size, with the same colour, opacity, layer and tags. Where that font, often an embedded subset, has no
glyph for a character of the new text, the match is left as it was with a warning, unless you give a fallback font, which
keeps the colour and opacity.

```csharp
using Egap.Pdf;
using Egami.Fonts;

using PdfDocument pdf = PdfDocument.Open("contract.pdf");
pdf.RedactText("Confidential", new PdfFindOptions { MatchCase = false });
PdfReplaceResult replaced = pdf.ReplaceText("2025", "2026", options: new PdfReplaceOptions { FallbackFont = Typeface.FromFile("NotoSans.ttf") });
foreach (PdfWarning warning in replaced.Warnings)
{
    Console.WriteLine(warning.Message);                           // matches left as they were
}

pdf.Save("contract-2026.pdf");
```

`Sanitize` removes hidden data in one call: metadata, scripts, attachments, hidden layers, comments, form data, thumbnails
and old revisions. Metadata, associated files and private data go from every object, not only from the document and its
pages.

## PDF/A

The converter keeps the file's objects, fixes what it can, and reports every fix. If a rule cannot be met it changes
nothing and says why.

```csharp
using Egap.Pdf;

using PdfDocument archive = PdfDocument.Open("report.pdf");
PdfAReport conversion = PdfAConverter.Convert(archive, PdfAConformance.PdfA2u);
if (conversion.Succeeded)
{
    archive.Save("archive.pdf", new PdfSaveOptions { Linearize = true });   // linearized for fast web view
}
```

PDF/A-1b, 2a, 2b, 2u, 3a, 3b, 3u, 4 and 4f are written; levels 2a and 3a need a tagged file. Egap checks only the rules its writer and
converter enforce, so use a validator such as veraPDF when conformance must be proven.

A PDF/A output intent the file has stays. Without one, the intent gets `OutputIntentProfile`, else a profile from the
file's other intents that suits its colours, else sRGB. PDF/A allows one profile, so intents naming another lose it. The
files of file attachment annotations follow the same rules as the document's attachments. PDF/A-2 carries only attachments
that are PDF/A-1 or PDF/A-2 files, and PDF/A-4 also PDF/A-4 ones; PDF/A-3 and 4f carry any file.

A document cannot be converted, or saved as PDF/A, when a field's text cannot be drawn and its widget has no appearance
to keep. The message names the field, and the document stays as it was.

## E-invoices

`PdfInvoice.Embed` turns a PDF into a Factur-X or ZUGFeRD e-invoice: it attaches the invoice's XML under its standard name
with the relationship the standard asks for, converts the document to PDF/A-3 and writes the Factur-X schema into the XMP.
The profile is read from the XML unless you give it. `PdfInvoice.Read` gives the XML back, with its standard and profile,
and also reads ZUGFeRD 1.0 and 2.0 files. Egap does not write the XML itself; your invoicing system does.

```csharp
using Egap.Pdf;

using PdfDocument pdf = PdfDocument.Open("invoice.pdf");
PdfAReport report = PdfInvoice.Embed(pdf, File.ReadAllBytes("factur-x.xml"));
pdf.Save("invoice-facturx.pdf");

using PdfDocument received = PdfDocument.Open("received.pdf");
if (PdfInvoice.Read(received) is PdfInvoice invoice)
{
    Console.WriteLine($"{invoice.FileName}: {invoice.Profile}");
}

received.Attachments.Add("data.csv", File.ReadAllBytes("data.csv"), PdfAttachmentRelationship.Data, "text/csv");
```

## Recipes

Short answers to common tasks in this area. Each one is complete: open, change, save.

### Redact a phrase

```csharp
using System.Text.RegularExpressions;
using Egap.Pdf;

using PdfDocument pdf = PdfDocument.Open("statement.pdf");
pdf.RedactText("Ola Nordmann", new PdfFindOptions { MatchCase = false });
pdf.RedactText(new Regex(@"\b\d{11}\b"));                 // Norwegian national identity numbers
pdf.Save("statement-redacted.pdf");                      // written whole, so nothing redacted survives
```

### Turn an HTML invoice into a Factur-X PDF/A-3

```csharp
using Egap.Documents;
using Egap.Documents.Pdf;
using Egap.Pdf;

HtmlFormat.Register();                                           // once at startup: PdfConvert.FromFile reads .html
using PdfDocument invoice = PdfConvert.FromFile("invoice.html", new PdfConvertOptions
{
    PageSize = PdfPageSize.A4,
    Margins = PageMargins.All(Length.Mm(15)),
});
PdfAReport report = PdfInvoice.Embed(invoice, File.ReadAllBytes("factur-x.xml"));   // PDF/A-3b with the XML attached
if (report.Succeeded)
{
    invoice.Save("invoice-2026-118.pdf");
}
```
