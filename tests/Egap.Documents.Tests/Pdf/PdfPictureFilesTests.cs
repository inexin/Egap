using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Tests.Pdf;

/// <summary>PDF pictures kept in DOCX and ODT files: written beside a PNG, and read back as PDF pictures.</summary>
public sealed class PdfPictureFilesTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };

    /// <summary>A PDF of <paramref name="count"/> pages, each saying "Source page N", its font embedded.</summary>
    private static byte[] Pages(int count)
    {
        Document document = new();
        Body body = document.AddSection().Body;
        for (int i = 1; i <= count; i++)
        {
            Paragraph paragraph = body.AddParagraph($"Source page {i}");
            if (i < count)
            {
                paragraph.AddBreak(BreakKind.Page);
            }
        }

        using MemoryStream stream = new();
        document.SaveAsPdf(stream, new PdfExportOptions { Layout = Isolated });
        return stream.ToArray();
    }

    private static Document WithPicture(ImageData image)
    {
        Document document = new();
        Body body = document.AddSection().Body;
        body.AddParagraph("Before");
        body.AddParagraph().AddPicture(image, 306, 396);
        return document;
    }

    private static byte[] Save(Document document, DocumentFormatKind format)
    {
        using MemoryStream stream = new();
        if (format == DocumentFormatKind.Docx)
        {
            document.SaveAsDocx(stream);
        }
        else
        {
            OdtFormat.Save(document, stream);
        }

        return stream.ToArray();
    }

    private static Document Load(byte[] file) => Document.Load(new MemoryStream(file));

    private static string PdfText(Document document)
    {
        using MemoryStream stream = new();
        document.SaveAsPdf(stream, new PdfExportOptions { Layout = Isolated });
        using PdfDocument pdf = PdfDocument.Open(stream.ToArray());
        return string.Join("\n", pdf.Pages.Select(p => p.ExtractText()));
    }

    /// <summary>Whether any page of the PDF a document exports draws an image XObject, forms' own included.</summary>
    private static bool DrawsAnImage(Document document)
    {
        using MemoryStream stream = new();
        document.SaveAsPdf(stream, new PdfExportOptions { Layout = Isolated });
        using PdfDocument pdf = PdfDocument.Open(stream.ToArray());
        HashSet<PdfStream> seen = [];
        bool Walk(PdfDictionary? resources) =>
            resources?.Get<PdfDictionary>("XObject") is { } xobjects && xobjects.Entries.Any(e => e.Value.Resolve() is PdfStream s && seen.Add(s)
                && (s.Dictionary.GetName("Subtype")?.Value == "Image" || Walk(s.Dictionary.Get<PdfDictionary>("Resources"))));
        return pdf.Pages.Any(p => Walk(p.Resources as PdfDictionary));
    }

    private static Dictionary<string, byte[]> Entries(byte[] zip)
    {
        using ZipArchive archive = new(new MemoryStream(zip));
        return archive.Entries.Where(e => e.Length > 0 || !e.FullName.EndsWith('/')).ToDictionary(e => e.FullName, e =>
        {
            using Stream s = e.Open();
            using MemoryStream copy = new();
            s.CopyTo(copy);
            return copy.ToArray();
        });
    }

    private static byte[] Zip(IEnumerable<(string Name, byte[] Bytes)> entries)
    {
        using MemoryStream stream = new();
        using (ZipArchive archive = new(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, byte[] bytes) in entries)
            {
                using Stream s = archive.CreateEntry(name, name == "mimetype" ? CompressionLevel.NoCompression : CompressionLevel.Optimal).Open();
                s.Write(bytes);
            }
        }

        return stream.ToArray();
    }

    private static bool IsPng(ImageData? image) => image is not null && image.Bytes.Span.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47]);

    [Fact]
    public void DocxShowsThePngAndKeepsThePdf()
    {
        byte[] source = Pages(2);
        byte[] docx = Save(WithPicture(ImageData.FromPdf(source, 2)), DocumentFormatKind.Docx);

        Dictionary<string, byte[]> parts = Entries(docx);
        byte[] pdf = Assert.Single(parts, p => p.Key.EndsWith(".pdf", StringComparison.Ordinal)).Value;
        Assert.Equal(source, pdf);
        Assert.Single(parts, p => p.Key.StartsWith("word/media/", StringComparison.Ordinal) && p.Key.EndsWith(".png", StringComparison.Ordinal));
        Assert.Contains("application/pdf", Encoding.UTF8.GetString(parts["[Content_Types].xml"]), StringComparison.Ordinal);

        // The blip Word shows is the PNG; Egap's own extension inside it names the PDF and its page.
        XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main", r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XElement blip = XDocument.Parse(Encoding.UTF8.GetString(parts["word/document.xml"])).Descendants(a + "blip").Single();
        XDocument rels = XDocument.Parse(Encoding.UTF8.GetString(parts["word/_rels/document.xml.rels"]));
        string Target(string? id) => rels.Root!.Elements().Single(e => (string?)e.Attribute("Id") == id).Attribute("Target")!.Value;
        Assert.EndsWith(".png", Target((string?)blip.Attribute(r + "embed")), StringComparison.Ordinal);
        XElement pdfBlip = blip.Descendants().Single(e => e.Name.LocalName == "pdfBlip");
        Assert.EndsWith(".pdf", Target((string?)pdfBlip.Attribute(r + "embed")), StringComparison.Ordinal);
        Assert.Equal("application/pdf; page=2", (string?)pdfBlip.Attribute("type"));
    }

    [Theory]
    [InlineData(DocumentFormatKind.Docx)]
    [InlineData(DocumentFormatKind.Odt)]
    public void APdfPictureReadsBackAsAPdfPicture(DocumentFormatKind format)
    {
        Document read = Load(Save(WithPicture(ImageData.FromPdf(Pages(2), 2)), format));

        Picture picture = Assert.Single(read.Descendants<Picture>());
        Assert.True(picture.IsPdfPage);
        Assert.True(IsPng(picture.Fallback));
        Assert.Equal(306, picture.Width, 1);
        Assert.Equal(396, picture.Height, 1);

        // ODT keeps the one page alone, so it reads back as page 1 of a file with that page only.
        Assert.Equal(format == DocumentFormatKind.Docx ? 2 : 1, picture.PdfPageNumber);
        Assert.Equal(format == DocumentFormatKind.Docx ? 2 : 1, PictureDrawers.PdfPageCount(picture.Image.Bytes));

        // A PDF export draws the page as vectors, with its text: the page the file was asked for, not page 1.
        string text = PdfText(read);
        Assert.Contains("Source page 2", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Source page 1", text, StringComparison.Ordinal);
        Assert.False(DrawsAnImage(read));
    }

    [Theory]
    [InlineData(DocumentFormatKind.Docx)]
    [InlineData(DocumentFormatKind.Odt)]
    public void APdfPictureSurvivesTwoRoundTrips(DocumentFormatKind format)
    {
        Document once = Load(Save(WithPicture(ImageData.FromPdf(Pages(2), 2)), format));
        byte[] twice = Save(once, format);
        Document read = Load(twice);

        Picture picture = Assert.Single(read.Descendants<Picture>());
        Assert.True(picture.IsPdfPage);
        Assert.True(IsPng(picture.Fallback));
        Assert.Single(Entries(twice), p => p.Key.EndsWith(".pdf", StringComparison.Ordinal));
        Assert.Contains("Source page 2", PdfText(read), StringComparison.Ordinal);
        Assert.False(DrawsAnImage(read));
    }

    [Fact]
    public void OdtKeepsThePageAndAPngAsLibreOfficeDoes()
    {
        byte[] odt = Save(WithPicture(ImageData.FromPdf(Pages(3), 3)), DocumentFormatKind.Odt);

        Dictionary<string, byte[]> entries = Entries(odt);
        byte[] pdf = Assert.Single(entries, p => p.Key.StartsWith("Pictures/", StringComparison.Ordinal) && p.Key.EndsWith(".pdf", StringComparison.Ordinal)).Value;
        Assert.Equal(1, PictureDrawers.PdfPageCount(pdf));
        Assert.Single(entries, p => p.Key.StartsWith("Pictures/", StringComparison.Ordinal) && p.Key.EndsWith(".png", StringComparison.Ordinal));

        // One frame holds the PDF first and the PNG as its replacement, each named in the manifest with its media type.
        XNamespace draw = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0";
        XElement frame = XDocument.Parse(Encoding.UTF8.GetString(entries["content.xml"])).Descendants(draw + "frame").Single();
        Assert.Equal(["application/pdf", "image/png"], frame.Elements(draw + "image").Select(i => (string?)i.Attribute(draw + "mime-type")));
        string manifest = Encoding.UTF8.GetString(entries["META-INF/manifest.xml"]);
        Assert.Contains("manifest:media-type=\"application/pdf\"", manifest, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OdtReadsAPdfImageWithAReplacement(bool pdfFirst)
    {
        // As LibreOffice stores a PDF image: the PDF in Pictures, with a PNG replacement in the same frame. The PDF names no
        // media type, so the reader tells it by its bytes.
        byte[] pdf = Pages(1);
        byte[] png = PictureDrawers.Portable(ImageData.FromPdf(pdf)).Bytes.ToArray();
        string pdfImage = """<draw:image xlink:href="Pictures/page.pdf" xlink:type="simple" xlink:show="embed" xlink:actuate="onLoad"><text:p/></draw:image>""";
        string pngImage = """<draw:image xlink:href="Pictures/page.png" xlink:type="simple" xlink:show="embed" xlink:actuate="onLoad" draw:mime-type="image/png"/>""";
        string content = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0" xmlns:draw="urn:oasis:names:tc:opendocument:xmlns:drawing:1.0" xmlns:svg="urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0" xmlns:xlink="http://www.w3.org/1999/xlink" office:version="1.4">
            <office:body><office:text><text:p><draw:frame draw:name="Image1" text:anchor-type="as-char" svg:width="10.583cm" svg:height="13.688cm">{(pdfFirst ? pdfImage + pngImage : pngImage + pdfImage)}</draw:frame></text:p></office:text></office:body>
            </office:document-content>
            """;
        string manifest = """
            <?xml version="1.0" encoding="UTF-8"?>
            <manifest:manifest xmlns:manifest="urn:oasis:names:tc:opendocument:xmlns:manifest:1.0" manifest:version="1.4">
             <manifest:file-entry manifest:full-path="/" manifest:version="1.4" manifest:media-type="application/vnd.oasis.opendocument.text"/>
             <manifest:file-entry manifest:full-path="content.xml" manifest:media-type="text/xml"/>
             <manifest:file-entry manifest:full-path="Pictures/page.pdf" manifest:media-type="application/pdf"/>
             <manifest:file-entry manifest:full-path="Pictures/page.png" manifest:media-type="image/png"/>
            </manifest:manifest>
            """;
        byte[] odt = Zip([
            ("mimetype", Encoding.ASCII.GetBytes("application/vnd.oasis.opendocument.text")),
            ("META-INF/manifest.xml", Encoding.UTF8.GetBytes(manifest)),
            ("content.xml", Encoding.UTF8.GetBytes(content)),
            ("Pictures/page.pdf", pdf),
            ("Pictures/page.png", png),
        ]);

        Picture picture = Assert.Single(Load(odt).Descendants<Picture>());
        Assert.True(picture.IsPdfPage);
        Assert.Equal(1, picture.PdfPageNumber);
        Assert.Equal(png, picture.Fallback!.Bytes.ToArray());
        Assert.Equal(300, picture.Width, 0);
    }

    [Fact]
    public void DocxReadsAPdfBlipOtherProducersWrite()
    {
        // Another producer may point the blip straight at a PDF part: it reads as a PDF picture of the first page.
        byte[] docx = Save(WithPicture(ImageData.FromPdf(Pages(2), 2)), DocumentFormatKind.Docx);
        Dictionary<string, byte[]> parts = Entries(docx);
        XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main", r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XDocument document = XDocument.Parse(Encoding.UTF8.GetString(parts["word/document.xml"]));
        XElement blip = document.Descendants(a + "blip").Single();
        XElement pdfBlip = blip.Descendants().Single(e => e.Name.LocalName == "pdfBlip");
        blip.SetAttributeValue(r + "embed", (string?)pdfBlip.Attribute(r + "embed"));
        blip.RemoveNodes();
        parts["word/document.xml"] = Encoding.UTF8.GetBytes(document.ToString(SaveOptions.DisableFormatting));
        string rels = Encoding.UTF8.GetString(parts["word/_rels/document.xml.rels"]);
        parts["word/_rels/document.xml.rels"] = Encoding.UTF8.GetBytes(rels.Replace("urn:egap:relationships:pdf", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/image", StringComparison.Ordinal));

        Picture picture = Assert.Single(Load(Zip(parts.Select(p => (p.Key, p.Value)))).Descendants<Picture>());
        Assert.True(picture.IsPdfPage);
        Assert.Equal(1, picture.PdfPageNumber);
        Assert.Null(picture.Fallback);
    }

    [Theory]
    [InlineData(DocumentFormatKind.Docx)]
    [InlineData(DocumentFormatKind.Odt)]
    public void APictureGivenAFallbackKeepsIt(DocumentFormatKind format)
    {
        byte[] source = Pages(1);
        ImageData fallback = PictureDrawers.Portable(new ImageData(Pages(2), "application/pdf; page=2"));
        Document document = WithPicture(ImageData.FromPdf(source));
        document.Descendants<Picture>().Single().Fallback = fallback;

        Picture picture = Assert.Single(Load(Save(document, format)).Descendants<Picture>());
        Assert.True(picture.IsPdfPage);
        Assert.Equal(fallback.Bytes.ToArray(), picture.Fallback!.Bytes.ToArray());
    }

    [Fact]
    public void OtherPicturesStayAsTheyWere()
    {
        ImageData png = PictureDrawers.Portable(ImageData.FromPdf(Pages(1)));
        foreach (DocumentFormatKind format in new[] { DocumentFormatKind.Docx, DocumentFormatKind.Odt })
        {
            byte[] file = Save(WithPicture(png), format);
            Assert.DoesNotContain(Entries(file), p => p.Key.EndsWith(".pdf", StringComparison.Ordinal));
            Picture picture = Assert.Single(Load(file).Descendants<Picture>());
            Assert.False(picture.IsPdfPage);
            Assert.Equal("image/png", picture.Image.ContentType);
        }
    }
}
