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

Pictures keep how they are stored. A JPEG goes in as it is. A palette PNG without transparency, not interlaced
and stored with row filters, goes in with its pixel data as stored, behind the PNG predictors: nothing is decoded, and the
data is deflated again only where that is smaller. It is read once first to check that it is whole (the zlib header, the
checksum, the size of every row); a PNG that fails the check is decoded and written the usual way. A picture stored with a
palette (PNG, GIF, BMP, TIFF, TGA, ICO, CUR and PSD) is written over `/Indexed` with 1, 2, 4 or 8 bits per pixel, counting only
the colours it uses; black and white and gray ramps become gray samples, and transparency becomes a soft mask (one bit a pixel
where every entry is clear or solid). The file is smaller than with the picture expanded to RGB. The same holds for pictures
in a report exported to PDF and for `Optimize`. A picture of RGB or gray pixels with at most 16 colours (screenshots,
charts, logos) is written the same way, over `/Indexed` at 1, 2 or 4 bits, where that repays the table (not for a picture of fewer than 1,024 pixels).

## Find text

`FindText` finds a phrase or a regular expression on every page, or on the pages a range chooses. Each match has its page,
its text, its glyphs and one quadrilateral per line, so it can be highlighted or redacted; on slanted text the
quadrilateral is turned with the line, and redaction marks such a match glyph by glyph. A phrase is found where it wraps
onto the next line of a paragraph, and any white space in it matches any white space on the page. In Hebrew and Arabic
text, numbers and Latin phrases are read in their own order.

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

### Keep a map's coordinates

A GeoTIFF turned into a PDF keeps its coordinates: each page gets a geospatial viewport, so Acrobat's geolocation tool, QGIS
and GDAL show latitude and longitude under the cursor. For a map you place yourself, register it over the box you drew it in.

```csharp
using Egami;
using Egami.Drawing;
using Egami.Metadata;
using Egami.Pixels;
using Egap.Pdf;

using (PdfDocument map = PdfDocument.FromImages(["oslo-utm32.tif"]))   // KeepGeoReference = false leaves them out
{
    map.Save("oslo.pdf");
}

using PdfDocument report = PdfDocument.Create();
PdfPage page = report.Pages.AddBlank(PdfPageSize.A4.ToRectangle());
using Raster<Rgba8> raster = Raster.Load<Rgba8>("oslo-utm32.tif");
RectF box = new(40, 120, 515, 600);                                    // points from the top left, as the canvas draws
using (PdfCanvas canvas = new(page))
{
    canvas.DrawImage(raster, box);
}

page.GeoViewports.Add(box, raster.Metadata.GeoReference!, raster.Width, raster.Height, "Oslo");
report.Save("report.pdf");
```

Egap converts WGS 84, Web Mercator and the WGS 84 and ETRS89 UTM zones itself. For any other coordinate reference system with an
EPSG code, pass a function that turns its coordinates into latitude and longitude as the last argument of `Add`; without one
the map is placed without coordinates and `PdfDocument.Warnings` says why. A map page made from a very large image is kept
within 200 inches, the largest page Acrobat opens.

Reading a map back works on PDFs from Egap, GDAL, Acrobat and other map tools: a page's `GeoViewports` turn positions on the
page into latitude and longitude and back, and a render of a page with one map carries its coordinates, so saving it as
`.tif` writes a GeoTIFF (`egap render map.pdf -o map-{page}.tif` does the same).

```csharp
using Egami;
using Egami.Metadata;
using Egami.Pixels;
using Egap.Pdf;

using PdfDocument pdf = PdfDocument.Open("oslo.pdf");
PdfPage page = pdf.Pages[0];
foreach (PdfGeoViewport viewport in page.GeoViewports)
{
    PdfRectangle box = viewport.Bounds;                                  // default user space, y up
    GeoLatLong? topLeft = viewport.PageToLatLong(box.Left, box.Top);
    PdfPoint? there = viewport.LatLongToPage(59.91, 10.75);
    Console.WriteLine($"{viewport.Name} EPSG:{viewport.Epsg} top left {topLeft} Oslo at {there}");
}

using Raster<Rgba8> render = page.Render(new PdfRenderOptions { Dpi = 150 });  // KeepGeoReference = false leaves it out
render.Save("oslo-150dpi.tif");                                          // render.Metadata.GeoReference is set
```

A coordinate reference system Egap does not convert is fitted in latitude and longitude instead (`UsesProjection` is false),
which is close for a city map and less so for a country; such a render carries no coordinates. A map stored on an image
rather than on the page is read with `page.GetImageGeoViewports()`.

A GeoTIFF picture in a report keeps its coordinates too: exporting a document from DOCX, ODT, HTML, Markdown or code to PDF
registers each map picture over where it is drawn, cropped, scaled, turned or mirrored, and a page with two maps gets two
viewports. `PdfExportOptions.KeepGeoReference = false` (or `PdfConvertOptions.KeepGeoReference = false`) leaves them out.

```csharp
using Egap.Documents;
using Egap.Documents.Pdf;
using Egap.Pdf;

// A Word report with a GeoTIFF picture; Markdown and HTML (with their add-ons registered) work the same way.
using (PdfDocument pdf = PdfConvert.FromFile("survey.docx"))
{
    pdf.Save("survey.pdf");
}

Document report = new();
DocumentBuilder builder = new(report);
builder.Writeln("Site plan");
Egap.Documents.Picture map = builder.InsertImage(new ImageData(File.ReadAllBytes("oslo-utm32.tif"), "image/tiff"), 400, 300);
map.Crop = (0.1, 0.1, 0.1, 0.1);                                          // the coordinates follow the crop
report.SaveAsPdf("report.pdf", new PdfExportOptions { KeepGeoReference = true });
```

A map inside a drawing (a DrawingML shape or group) is registered through the drawing's turn and mirror. RTF has no TIFF
pictures, so a document saved as RTF writes the map as a PNG without its coordinates.
