# Guides

Each guide covers one area of Egap: what it does, the options and their defaults, and the limits. Some guides end with
**Recipes**, short complete answers to common tasks such as merging files or adding page numbers, with code you can copy.

The guides are grouped by package, and within a group they are in alphabetical order. Each document format has its own
page in [Document formats](../formats/index.md). If you are new, read [Getting started](../getting-started.md) first, and
[Packages](../packages.md) to pick what to install.

## Egap.Pdf

Reading, editing, rendering and saving PDF files.

- [Editing PDF files](editing.md): pages, metadata, outlines, annotations and forms; damaged and encrypted files; saving.
- [Fonts](fonts.md): the open fonts that stand in for missing ones, where a document's fonts come from, and how they go into a PDF.
- [OCR and searchable scans](ocr.md): making scanned PDFs searchable through an OCR engine you plug in.
- [PDF tools](pdf-tools.md): optimize, stamps and imposition, page ranges, compare and clean-up.
- [Print production](print-production.md): preflight against a print profile, separations and ink coverage, colour conversion, PDF/X and overprint preview.
- [Redaction and PDF/A](redaction-and-pdfa.md): true redaction, replacing text, PDF/A and e-invoices.
- [Rendering pages](rendering.md): pages to images, or onto any Egami canvas.
- [Signatures](signatures.md): signing, verifying, and keys on smart cards and HSMs.
- [Text, images and drawing](text-images-drawing.md): text extraction, finding text, images, drawing on a page, and writing a PDF page by page.

## Egap.Documents

One document model for DOCX, DOC, RTF, OpenDocument Text, XSL-FO, HTML, Markdown and plain text, its page layout, and conversions to and from PDF.

- [Comparing documents](comparing-documents.md): two versions compared into tracked changes, with moves, formatting,
  headers and footers, notes and comments; the list of changes and a printed redline.
- [Flow documents](flow-documents.md): the document model, editing, text options, barcodes, mail merge and page layout.
- [Moving to Egap.Documents 2.0](migrating-to-2.0.md): the new packages and namespaces, and what else changed.
- [PDF export and conversion](pdf-export-and-conversion.md): documents to PDF, one-line conversions, and PDF back to
  documents.
- [Reports in code](reports.md): the fluent report API, with rows, tables, grids, styles, components and paging, and the
  live preview tool.

## Egap.Presentations

PowerPoint files read and edited from code.

- [Presentations](presentations.md): masters, layouts, themes, slides and shapes, transitions and animations, passwords
  and file kinds, saving with everything else kept, decks as documents (DOCX, HTML, Markdown, RAG chunks) and the egap
  command on decks.

## Egap.Spreadsheets

Workbooks built and edited from code.

- [Charts](charts.md): one chart model for workbooks and Word documents: reading, editing, creating and saving.
- [Spreadsheets](spreadsheets.md): workbooks, sheets, cells, ranges, formulas and cell styles.
- [Spreadsheets and documents](spreadsheets-and-documents.md): XLSX and CSV as documents, and the tables of documents and PDFs as sheets.

## Document formats

The [overview](../formats/index.md) says what each format reads and writes, and how a file's format is found; then one page
per format, with its options:

- [Docling JSON](../formats/docling-json.md)
- [DOCX](../formats/docx.md)
- [E-mail (EML)](../formats/email.md), in the Egap.Documents.Email package
- [EPUB](../formats/epub.md), in the Egap.Documents.Html package
- [HTML](../formats/html.md), in the Egap.Documents.Html package
- [Markdown](../formats/markdown.md), in the Egap.Documents.Markdown package
- [MHTML](../formats/mhtml.md), in the Egap.Documents.Html package
- [OpenDocument Text](../formats/odt.md)
- [Plain text](../formats/text.md)
- [RTF](../formats/rtf.md)
- [Word 4 and 5 for the Macintosh](../formats/word-mac.md), read only
- [XSL-FO](../formats/xsl-fo.md), read only
