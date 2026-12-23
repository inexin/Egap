# Egap.Pdf

A fully managed, MIT-licensed PDF library for .NET 10. It reads PDF files, damaged and encrypted ones included, edits them
and saves them incrementally or by full rewrite. Images, fonts and drawing come from [Egami](https://www.nuget.org/packages/Egami),
which is managed too: no native binaries, no P/Invoke.

- Pages, outlines, labels, metadata, attachments, layers, annotations and forms (XFA data included); merge and split.
- Content streams, text extraction in reading order, image extraction and replacement, drawing through an Egami canvas,
  and writing a PDF page by page through Egami's page writer (System.Drawing printing included).
- Images to pages, with GeoTIFF maps kept as geospatial PDF that map viewers show latitude and longitude for.
- Rendering to rasters or onto any Egami canvas.
- Signatures (PAdES B-B to B-LTA) and verification, true redaction, PDF/A, tagged PDF, linearization, and searchable scans through any OCR engine you plug in.
- DjVu books to small, searchable PDFs: each page in layers (JPEG or JPEG 2000 paper, JBIG2 text) with its hidden text, links, outline and page labels.
- XPS and OpenXPS to PDF: paths stay vectors and text stays text, with colour spaces, links, bookmarks and tags kept.
- PostScript and EPS to PDF, run by Egap's own interpreter: text stays text, drawings stay vectors, and no Ghostscript or
  printer driver is needed.
- Find, redact and replace text by phrase or regular expression; Factur-X and ZUGFeRD e-invoices.
- Tools: optimize, N-up and booklets, stamps and Bates numbers, compare, blank page removal and deskew.
- Print: preflight against a print profile, ink separations and total ink coverage, colour conversion to CMYK, PDF/X, overprint preview.

PDF to DOCX, HTML or Markdown, and documents to tagged PDF, are in
[Egap.Documents](https://www.nuget.org/packages/Egap.Documents).

```csharp
using Egap.Pdf;

using PdfDocument pdf = PdfDocument.Open("in.pdf");
Console.WriteLine(pdf.Pages[0].ExtractText());                   // lines in reading order

pdf.Metadata.Title = "Quarterly report";
pdf.Outline.Add("Summary", PdfDestination.ToPage(pdf.Pages[0]));
pdf.Save("out.pdf");                                             // incremental: the original bytes plus the changes

using Egami.Raster<Egami.Pixels.Rgba8> image = pdf.Pages[0].Render(new PdfRenderOptions { Dpi = 150 });
image.Save("page.png");
```

Source, more examples and the changelog: [github.com/inexin/Egap](https://github.com/inexin/Egap).
