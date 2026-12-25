# Editing PDF files

`PdfDocument` opens a file, lets you change its pages, navigation, annotations and forms, and saves it.

```csharp
using Egap.Pdf;

using PdfDocument pdf = PdfDocument.Open("in.pdf", new PdfReadOptions { Password = "secret" });
foreach (PdfWarning warning in pdf.Warnings) Console.WriteLine(warning);

pdf.Pages.Move(0, pdf.Pages.Count - 1);                  // pages: insert, remove, move, labels
pdf.Metadata.Title = "Quarterly report";                 // Info and XMP kept in step
pdf.Outline.Add("Summary", PdfDestination.ToPage(pdf.Pages[0]));
pdf.Pages[0].Annotations.Add(new PdfHighlightAnnotation(PdfTextMarkupAnnotation.Quad(new PdfRectangle(72, 700, 300, 714))));

if (pdf.Form.TryGetField("customer.name", out PdfField field) && field is PdfTextField name)
{
    name.Value = "Ada Lovelace";                         // the widget is redrawn
}

pdf.Form.Flatten();                                      // fields drawn into the pages and removed
pdf.Save("out.pdf");                                     // incremental: the original bytes plus the changes
```

## New form fields

`PdfForm` adds text fields, check boxes, radio groups, combo and list boxes, push buttons and empty signature fields, each
with a widget and an appearance drawn for it. A name with dots, such as `customer.name`, puts the field under a parent.

```csharp
using Egap.Pdf;

using PdfDocument pdf = PdfDocument.Open("blank.pdf");
pdf.Form.AddTextField("customer.name", 0, new PdfRectangle(72, 700, 300, 720), new PdfTextFieldOptions { MaxLength = 60, Required = true });
pdf.Form.AddCheckBox("terms", 0, new PdfRectangle(72, 660, 86, 674));
pdf.Form.AddRadioGroup("size", [(0, new PdfRectangle(72, 620, 86, 634), "S"), (0, new PdfRectangle(100, 620, 114, 634), "M")], selected: "S");
pdf.Form.AddComboBox("country", 0, new PdfRectangle(72, 580, 220, 596), ["Norway", "Sweden"]);
pdf.Form.AddSignatureField("approval", 0, new PdfRectangle(72, 480, 272, 540));
pdf.Save("form.pdf");
```

## Form data

`PdfFormData` holds field values outside a PDF, in four formats: FDF, XFDF, Acrobat's XML form data and its
tab-delimited text. `PdfFormData.Read` finds the format from the bytes and needs no PDF, so a server can read what a
viewer's submit button sent. `ImportData` fills a form through the field setters, so every widget is redrawn, and returns
which names it filled, which the form does not have (skipped, not errors) and which fields are read-only. Read-only
fields are set unless `SkipReadOnly` is given. `ExportData` writes every field's value, or only those you name.

```csharp
using Egap.Pdf;

using PdfDocument pdf = PdfDocument.Open("application.pdf");
PdfFormImportResult result = pdf.Form.ImportData(PdfFormData.Read("answers.xfdf"));
foreach (string name in result.Unknown) Console.WriteLine($"No field {name}");
pdf.Save("filled.pdf");

using FileStream fdf = File.Create("answers.fdf");
pdf.Form.ExportData(fdf, PdfFormDataFormat.Fdf, fileName: "application.pdf");

PdfFormData rows = PdfFormData.Read("people.txt");      // one record per line after the names
pdf.Form.ImportData(rows, new PdfFormImportOptions { Record = 1, SkipReadOnly = true });
```

Names are fully qualified (`customer.name`), however the format nests them. A list box takes several values; rich text
is read as plain text. FDF JavaScript, page templates and embedded FDF files are not run or read: each leaves a
`PdfWarning` in `PdfFormData.Warnings`. So do nested names over 8,192 characters and a file that gives far more text or
comment data than its size can account for: what is over the limit is not read.

`Form.Reset` puts fields back to their default values. Signature fields and push buttons are left as they are, so a reset
never removes a signature.

### Comments in FDF and XFDF

FDF and XFDF also carry comments: notes, free text, lines, squares, circles, polygons, polylines, highlights and other
text markup, carets, stamps, ink and redactions, each with the index of its page, its popup and the comment it replies
to. `ExportComments` takes them out of a PDF and `ImportComments` adds them to another, copying each annotation and
drawing its appearance where Egap draws the subtype; appearance streams are not carried. A comment whose name (`/NM`) is
on its page already is left out, so importing the same file twice adds it once.

```csharp
using Egap.Pdf;

using PdfDocument reviewed = PdfDocument.Open("reviewed.pdf");
using (FileStream xfdf = File.Create("comments.xfdf"))
{
    reviewed.ExportComments(xfdf, PdfFormDataFormat.Xfdf, fileName: "reviewed.pdf");
}

using PdfDocument clean = PdfDocument.Open("clean.pdf");
PdfCommentImportResult result = clean.ImportComments(PdfFormData.Read("comments.xfdf"));
Console.WriteLine($"{result.Added.Count} added, {result.NotOnAPage.Count} for pages the file lacks");
clean.Save("commented.pdf");
```

`PdfFormData.Comments` holds them as `PdfFormComment`s, so code can add its own, such as
`new PdfFormComment(0, new PdfHighlightAnnotation(quads))`, and write them with `Write`. File attachments, links and
other annotations are left out, with a warning when a file has them.

## Damaged and encrypted files

Egap repairs what it can while reading: broken cross-reference tables, wrong lengths, bad page trees. Each repair adds a
`PdfWarning`. With `PdfReadOptions.Strict` set, the first problem throws a `PdfException` instead. Encrypted files open with
the user or owner password; RC4 and AES up to AES-256 are read, and new encryption is written as AES-256, over every
stream. A file whose attachments have a crypt filter of their own (`/EFF`) is read and saved that way.

## Passwords and permissions

A PDF that is not encrypted allows everything: printing at full quality, copying text and graphics, extraction for
accessibility, changes and form filling. To limit what readers may do, save with `PdfEncryption.Aes256`: the user
password opens the file (empty to let anyone open it), the owner password lifts every limit, and `PdfPermissions` lists
what someone without the owner password may do. Viewers enforce the permissions; they are not a lock on the content.
`PdfDocument.Permissions` gives the permissions of a file that is open. PDF/A and linearized files cannot be encrypted.

```csharp
using Egap.Pdf;

using PdfDocument pdf = PdfDocument.Open("lesson.pdf");
pdf.Save("lesson-protected.pdf", new PdfSaveOptions
{
    Encryption = PdfEncryption.Aes256(userPassword: "", ownerPassword: "owner secret",
        PdfPermissions.Print | PdfPermissions.PrintHighQuality | PdfPermissions.CopyContent | PdfPermissions.ExtractForAccessibility),
});
```

A document saved as PDF takes the same options in `PdfExportOptions.Save` (see
[PDF export and conversion](pdf-export-and-conversion.md#documents-to-pdf)). `PdfEncryption.None` saves a file without
its encryption.

## Saving

By default a save appends only the changes to the original bytes (an incremental update), so signatures stay valid. A save
over the opened file under another name, such as a link or a network path, keeps its content. A full rewrite writes a
fresh, compact file:

```csharp
using Egap.Pdf;

using PdfDocument pdf = PdfDocument.Open("in.pdf");
using PdfDocument other = PdfDocument.Open("other.pdf");
using PdfDocument merged = PdfDocument.Merge(pdf, other);  // fields renamed on a clash, outlines appended
merged.Save("merged.pdf", new PdfSaveOptions { Mode = PdfSaveMode.Rewrite, Compression = PdfCompression.Compact });
```

## Recipes

Short answers to common tasks in this area. Each one is complete: open, change, save.

### Merge files and keep some pages

```csharp
using Egap.Pdf;

using PdfDocument cover = PdfDocument.Open("cover.pdf");
using PdfDocument report = PdfDocument.Open("report.pdf");
using PdfDocument merged = PdfDocument.Merge(cover, report);
using PdfDocument chosen = merged.ExtractPages(PdfPageRange.Parse("1-3,5,z"));
chosen.Save("merged.pdf");
```

### Make a portfolio of files

A portfolio shows its embedded files as the document, in a list with columns, as tiles, or opening one file first; the
PDF's own pages are the cover that viewers without portfolio support show, and they open on the file list. Files can go
in folders, up to 256 deep. `Remove` turns a portfolio back into a PDF with plain attachments. Member PDFs are not joined into one.

```csharp
using Egap.Pdf;

using PdfDocument pdf = PdfDocument.Open("cover.pdf");
PdfPortfolio portfolio = pdf.Portfolio;
portfolio.Create(PdfPortfolioView.Details);
portfolio.AddField("name", "Name", PdfPortfolioFieldType.FileName, order: 0);
portfolio.AddField("client", "Client", PdfPortfolioFieldType.Text, order: 1);
portfolio.Sort = [new PdfPortfolioSortKey("name")];

PdfPortfolioFolder reports = portfolio.AddFolder("Reports");
PdfAttachment q1 = portfolio.AddFile("q1.pdf", File.ReadAllBytes("q1.pdf"), reports, "application/pdf");
portfolio.SetValue(q1, "client", "Acme");
portfolio.InitialFile = q1.Name;
pdf.Save("portfolio.pdf");
```
