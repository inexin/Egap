# Text, images and drawing

Each page gives its text in reading order and the images drawn on it. `PdfCanvas` is an Egami canvas whose drawing becomes
PDF content, so anything you can draw with Egami.Drawing you can draw on a page.

```csharp
using Egami;
using Egami.Drawing;
using Egami.Pixels;
using Egap.Pdf;

using PdfDocument pdf = PdfDocument.Open("in.pdf");
PdfPage page = pdf.Pages[0];
Console.WriteLine(page.ExtractText());                   // lines in reading order

foreach (PdfPlacedImage placed in page.GetImages())      // where each image is drawn, and its pixels
{
    using Raster<Rgba8> pixels = placed.Image.ToRaster<Rgba8>();
}

using (PdfCanvas canvas = new(page))                     // Egami's canvas, drawn as PDF content over the page
{
    canvas.FillRect(new RectF(72, 72, 200, 20), new SolidPaint(new RgbaF32(1, 0.9f, 0, 0.5f)));
}

pdf.Save("out.pdf");
```

The canvas works in points from the top left of the page as a viewer shows it. Text drawn on it embeds a subset of the font.
What PDF cannot express exactly is drawn as an image, and each such fallback is counted in a warning.

## Find text

`FindText` finds a phrase or a regular expression on every page, or on the pages a range chooses. Each match has its page,
its text, its glyphs and one quadrilateral per line, so it can be highlighted or redacted. A phrase is found where it wraps
onto the next line of a paragraph, and any white space in it matches any white space on the page.

```csharp
using System.Text.RegularExpressions;
using Egap.Pdf;

using PdfDocument pdf = PdfDocument.Open("contract.pdf");
foreach (PdfTextMatch match in pdf.FindText("Confidential", new PdfFindOptions { MatchCase = false, WholeWord = true }))
{
    Console.WriteLine($"page {match.PageIndex + 1}: {match.Box}");
}

IReadOnlyList<PdfTextMatch> ids = pdf.FindText(new Regex(@"\b\d{11}\b"), new PdfFindOptions { Pages = PdfPageRange.Parse("1-3") });
```

## Write a PDF page by page

`PdfPageWriter` is an Egami page writer: code that draws a document a page at a time on Egami canvases, such as a report
or a print job, gets a PDF. Each page you begin becomes a PDF page of that size in points, a landscape page simply wider
than tall. The canvas works in units of 1/resolution inch from the page's top left. Shapes stay vectors and text stays
text, in embedded font subsets, so it can be selected, searched and extracted. The PDF is written when the writer closes;
an aborted writer writes no file.

```csharp
using System.Numerics;
using Egami.Drawing;
using Egami.Fonts;
using Egami.Pixels;
using Egap.Pdf;

Font font = new(Typeface.FromFile("NotoSans-Regular.ttf"), 12);
SolidPaint black = new(new RgbaF32(0, 0, 0, 1));
using (PdfPageWriter writer = new("report.pdf", new PdfPageWriterOptions { Title = "Report" }))
{
    Canvas page = writer.BeginPage(595, 842);                // A4 in points
    page.DrawText("Page one", new Vector2(72, 72), font, black);
    writer.EndPage();

    page = writer.BeginPage(842, 595, resolution: 600);      // A4 landscape, drawn in 1/600 inch
    page.DrawText("Page two", new Vector2(600, 600), new Font(font.Typeface, 100), black);
    writer.EndPage();
}                                                            // saved here
```

`new PdfPageWriter(stream)` writes to a stream, and `new PdfPageWriter(pdf)` adds the pages to a document you have open,
which you save yourself; an abort takes them away again.

## Recipes

### Print to PDF from System.Drawing code

[Egami.SystemDrawing](https://www.nuget.org/packages/Egami.SystemDrawing) runs System.Drawing code, printing included, on
Egami. Name the page writer as Windows' PDF printer once at startup, and code that prints to "Microsoft Print to PDF", or
to a file ending in .pdf, writes its PDF through Egap, on any operating system. The document's name becomes the PDF's title.

```cs
using Egami.SystemDrawing;
using Egami.SystemDrawing.Printing;
using Egap.Pdf;

SystemDrawingOptions.Printers.AddPdf(job => new PdfPageWriter(
    job.FileName ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), job.DocumentName + ".pdf"),
    new PdfPageWriterOptions { Title = job.DocumentName }));

using PrintDocument document = new() { DocumentName = "Invoice" };
document.PrinterSettings.PrinterName = PrinterRegistry.PdfPrinterName;   // "Microsoft Print to PDF"
document.PrintPage += (_, e) => e.Graphics!.DrawString("Hello", new Font("Arial", 12), Brushes.Black, 100, 100);
document.Print();                                                       // Documents/Invoice.pdf
```

Text is laid out on the printer's grid as GDI+ lays it out. Windows' own PDF printer sizes each font to whole device pixels, so
the same lines printed there run up to about half a percent shorter. Vertical text (`StringFormatFlags.DirectionVertical`)
and text filled with a brush other than an opaque solid colour are drawn as outlines, so they cannot be selected.
