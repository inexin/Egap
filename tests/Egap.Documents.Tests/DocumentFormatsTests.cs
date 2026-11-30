using System.Text;
using System.Text.RegularExpressions;

using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Tests;

/// <summary>Loading and saving without naming the format, telling formats apart, and Find.</summary>
public sealed class DocumentFormatsTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("egap-formats-").FullName;

    public void Dispose()
    {
        Directory.Delete(folder, recursive: true);
    }

    private static Document Sample()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        body.AddParagraph("Hello, world");
        body.AddParagraph("Second paragraph with world again");
        return document;
    }

    [Theory]
    [InlineData("a.docx")]
    [InlineData("a.txt")]
    [InlineData("a.pdf")]
    public void SaveByExtensionAndLoadBack(string name)
    {
        string path = Path.Combine(folder, name);

        IReadOnlyList<ConversionWarning> saved = Sample().Save(path);
        Document loaded = Document.Load(path, out IReadOnlyList<ConversionWarning> read);

        Assert.NotNull(saved);
        Assert.NotNull(read);
        Assert.Equal(path, loaded.FileName);
        Assert.Contains("Second paragraph with world again", loaded.GetText(), StringComparison.Ordinal);
    }

    [Fact]
    public void StreamsAreToldApartByTheirBytes()
    {
        using MemoryStream docx = new();
        DocxFormat.Save(Sample(), docx);
        docx.Position = 0;
        using MemoryStream html = new(Encoding.UTF8.GetBytes("\uFEFF  <!DOCTYPE html><p>From <b>HTML</b></p>"));
        using MemoryStream markdown = new(Encoding.UTF8.GetBytes("# From Markdown\n\n<b>inline html</b> stays text"));

        Assert.Contains("Hello, world", Document.Load(docx).GetText(), StringComparison.Ordinal);

        // The core alone reads neither HTML nor Markdown: the error names the add-on and the call that registers it.
        NotSupportedException noHtml = Assert.Throws<NotSupportedException>(() => Document.Load(html));
        Assert.Contains("Egap.Documents.Html", noHtml.Message, StringComparison.Ordinal);
        Assert.Contains("HtmlFormat.Register()", noHtml.Message, StringComparison.Ordinal);
        Assert.Throws<NotSupportedException>(() => Sample().Save(Path.Combine(folder, "a.html")));
        NotSupportedException missing = Assert.Throws<NotSupportedException>(() => Document.Load(markdown));
        Assert.Contains("Egap.Documents.Markdown", missing.Message, StringComparison.Ordinal);
        Assert.Contains("MarkdownFormat.Register()", missing.Message, StringComparison.Ordinal);
        Assert.Throws<NotSupportedException>(() => Sample().Save(Path.Combine(folder, "a.md")));
    }

    [Fact]
    public void UnknownExtensionsAndBinaryDataAreRefused()
    {
        NotSupportedException docling = Assert.Throws<NotSupportedException>(() => Sample().Save(Path.Combine(folder, "a.json")));
        Assert.Contains("DoclingJson.Write", docling.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => Sample().Save(Path.Combine(folder, "a.xyz")));
        using MemoryStream binary = new([0x00, 0x01, 0x02, 0x03]);
        Assert.Throws<DocumentException>(() => Document.Load(binary));
    }

    [Theory]
    [InlineData("%PDF-1.7\n%\u00e2\u00e3", null, DocumentFormatKind.Pdf)]
    [InlineData("junk before the header %PDF-2.0\n", "scan.bin", DocumentFormatKind.Pdf)]
    [InlineData("{ \"schema_name\": \"DoclingDocument\", \"version\": \"1.3.0\" }", "doc.json", DocumentFormatKind.DoclingJson)]
    [InlineData("\uFEFF{\"schema_name\":\"DoclingDocument\"}", null, DocumentFormatKind.DoclingJson)]
    [InlineData("{ \"name\": \"other\" }", "data.json", DocumentFormatKind.Markdown)]
    [InlineData("  <!DOCTYPE html><p>x</p>", null, DocumentFormatKind.Html)]
    [InlineData("<p>x</p>", "page.md", DocumentFormatKind.Markdown)]
    [InlineData("# Title", null, DocumentFormatKind.Markdown)]
    [InlineData("# Title", "notes.txt", DocumentFormatKind.Text)]
    [InlineData("plain", ".TXT", DocumentFormatKind.Text)]
    [InlineData("a,b", "prices.csv", DocumentFormatKind.Csv)]
    [InlineData("a,b", "prices.TSV", DocumentFormatKind.Csv)]
    [InlineData("a\0b", null, DocumentFormatKind.Unknown)]
    public void IdentifyTellsFormatsApartWithoutLoading(string content, string? fileName, DocumentFormatKind expected)
    {
        using MemoryStream stream = new(Encoding.UTF8.GetBytes(content));

        Assert.Equal(expected, Document.Identify(stream, fileName));
    }

    [Fact]
    public void IdentifyKnowsExcelWorkbooksAndLoadingOneNamesThePackage()
    {
        using MemoryStream workbook = new();
        using (System.IO.Compression.ZipArchive zip = new(workbook, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (string part in new[] { "[Content_Types].xml", "_rels/.rels", "xl/workbook.xml" })
            {
                using StreamWriter writer = new(zip.CreateEntry(part).Open());
                writer.Write("<x/>");
            }
        }

        workbook.Position = 0;
        Assert.Equal(DocumentFormatKind.Xlsx, Document.Identify(workbook));
        Assert.Equal(DocumentFormatKind.Xlsx, Document.Identify(workbook, "book.xlsx"));
        Assert.Equal(DocumentFormatKind.Xlsx, Document.Identify(workbook, "book.docx"));
        NotSupportedException error = Assert.Throws<NotSupportedException>(() => Document.Load(workbook));
        Assert.Contains("Egap.Spreadsheets", error.Message, StringComparison.Ordinal);

        using MemoryStream docx = new();
        DocxFormat.Save(Sample(), docx);
        docx.Position = 0;
        Assert.Equal(DocumentFormatKind.Docx, Document.Identify(docx));
        Assert.Equal(DocumentFormatKind.Xlsx, Document.Identify(docx, "renamed.xlsm"));
    }

    [Fact]
    public void IdentifyKnowsPowerPointDecksAndLoadingOneNamesThePackage()
    {
        using MemoryStream deck = new();
        using (System.IO.Compression.ZipArchive zip = new(deck, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (string part in new[] { "[Content_Types].xml", "_rels/.rels", "ppt/presentation.xml" })
            {
                using StreamWriter writer = new(zip.CreateEntry(part).Open());
                writer.Write("<x/>");
            }
        }

        deck.Position = 0;
        Assert.Equal(DocumentFormatKind.Pptx, Document.Identify(deck));
        Assert.Equal(DocumentFormatKind.Pptx, Document.Identify(deck, "talk.docx"));
        NotSupportedException error = Assert.Throws<NotSupportedException>(() => Document.Load(deck));
        Assert.Contains("Egap.Presentations", error.Message, StringComparison.Ordinal);
        Assert.Contains("PresentationDocument.Register()", error.Message, StringComparison.Ordinal);

        using MemoryStream docx = new();
        DocxFormat.Save(Sample(), docx);
        docx.Position = 0;
        Assert.Equal(DocumentFormatKind.Pptx, Document.Identify(docx, "renamed.ppsx"));
    }

    [Fact]
    public void IdentifyPutsTheStreamBackAndNeedsNoAddOn()
    {
        using MemoryStream docx = new();
        DocxFormat.Save(Sample(), docx);
        docx.Position = 0;
        Assert.Equal(DocumentFormatKind.Docx, Document.Identify(docx));
        Assert.Equal(0, docx.Position);

        string path = Path.Combine(folder, "page.html");
        File.WriteAllText(path, "<p>x</p>");
        Assert.Equal(DocumentFormatKind.Html, Document.Identify(path));
    }

    [Fact]
    public void PdfAndDoclingJsonLoadWithoutAnAddOn()
    {
        using MemoryStream pdf = new();
        Sample().SaveAsPdf(pdf);
        pdf.Position = 0;
        string docling = DoclingJson.Write(PdfLayoutAnalyzer.Analyze(PdfDocument.Open(pdf.ToArray()), cancellationToken: TestContext.Current.CancellationToken));
        using MemoryStream json = new(Encoding.UTF8.GetBytes(docling));

        Assert.Contains("Hello, world", Document.Load(pdf).GetText(), StringComparison.Ordinal);
        Assert.Equal(DocumentFormatKind.DoclingJson, Document.Identify(json));
        Assert.Contains("Hello, world", Document.Load(json).GetText(), StringComparison.Ordinal);
    }

    [Fact]
    public void PlainTextIsReadLineByLine()
    {
        Document document = TextFormat.Parse("First\tline\r\nSecond\n\nPage\fbreak\n");
        Paragraph[] paragraphs = [.. document.Sections[0].Body.Paragraphs];

        Assert.Equal(4, paragraphs.Length);
        Assert.Equal("Second", paragraphs[1].GetText().TrimEnd('\r'));
        Assert.IsType<Tab>(paragraphs[0].Inlines[1]);
        Assert.Equal("", paragraphs[2].GetText().TrimEnd('\r'));
        Assert.Equal(BreakKind.Page, Assert.IsType<Break>(paragraphs[3].Inlines[1]).Kind);
        Assert.Single(TextFormat.Parse("").Sections[0].Body.Paragraphs);
    }

    [Fact]
    public void FindReturnsMatchesAcrossRuns()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        paragraph.AddRun("Wor");
        paragraph.AddRun("ld and world, ");
        paragraph.AddRun("WORLDS");

        IReadOnlyList<TextMatch> words = document.Find("world", new FindOptions { WholeWord = true });
        IReadOnlyList<TextMatch> any = document.Find(new Regex("worlds?", RegexOptions.IgnoreCase));

        Assert.Equal([(0, "World"), (10, "world")], words.Select(m => (m.Start, m.Value)));
        Assert.All(words, m => Assert.Same(paragraph, m.Paragraph));
        Assert.Equal(3, any.Count);
        Assert.Equal("WORLDS", any[^1].Value);
    }
}
