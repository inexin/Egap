using System.IO.Compression;
using System.Text;

using Egap.Cli.Host;
using Egap.Presentations;
using Egap.Spreadsheets;

namespace Egap.Cli.Tests;

/// <summary>What a command takes from a folder with --recursive, it can read.</summary>
public sealed class FolderInputTests : IDisposable
{
    /// <summary>One sample of every kind a command takes from a folder, and one no command takes.</summary>
    private static readonly string[] Samples =
    [
        "pdf", "html", "htm", "xhtml", "mht", "mhtml", "epub", "md", "markdown", "mdown", "mkd", "txt", "text",
        "docx", "dotx", "docm", "dotm", "doc", "dot", "mcw", "rtf", "odt", "ott", "fodt", "fott", "fo", "xslfo", "fob", "xml", "eml", "emlx", "msg",
        "xlsx", "xlsm", "xltx", "xltm", "ods", "csv", "tsv", "tab",
        "pptx", "pptm", "ppsx", "ppsm", "potx", "potm", "ppt", "pps", "pot", "odp", "otp", "fodp",
        "png", "jpg", "jpeg", "gif", "bmp", "tif", "tiff", "webp", "djvu", "djv", "ps", "eps", "epsf", "epsi", "xps", "oxps",
    ];

    private static readonly string[] Pdf = ["pdf"];
    private static readonly string[] Books = ["xlsx", "xlsm", "xltx", "xltm"];
    private static readonly string[] Cells = [.. Books, "csv", "tsv", "tab"];
    private static readonly string[] Decks = ["pptx", "pptm", "ppsx", "ppsm", "potx", "potm", "ppt", "pps", "pot", "odp", "otp", "fodp"];
    private static readonly string[] Mail = ["eml", "emlx", "msg"];

    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Fact]
    public void EveryExtensionACommandTakesHasASample() => Assert.Empty(EgapSession.Convertible.Except(Samples));

    [Fact]
    public void ConvertReadsEveryFileItTakesFromAFolder()
    {
        WriteSamples();

        // Every kind but PDF itself, which convert does not write as PDF.
        File.Move(_tool.PathOf("in/s-pdf.pdf"), _tool.PathOf("s-pdf.pdf"));

        ToolRun run = _tool.Run("convert", "in", "-r", "-o", "out/{name}.pdf", "-j", "1");

        Assert.True(run.Code == ExitCodes.Success, run.Error);
        Assert.Equal(
            Samples.Except(["pdf", "ods"]).Select(e => $"s-{e}.pdf").Order(StringComparer.Ordinal),
            Directory.GetFiles(_tool.PathOf("out")).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("info")]
    [InlineData("text")]
    [InlineData("render", "-o", "out/{name}-{page}.png")]
    [InlineData("calc", "-o", "out/{name}.xlsx")]
    [InlineData("cells")]
    [InlineData("attach", "list")]
    [InlineData("form", "list")]
    [InlineData("pages", "--rotate", "90", "-o", "out/{name}.pdf")]
    public void ACommandReadsEveryFileItTakesFromAFolder(params string[] command)
    {
        WriteSamples();
        int words = command is ["attach" or "form", "list", ..] ? 2 : 1;

        ToolRun run = _tool.Run([.. command[..words], "in", "-r", "-j", "1", .. command[words..]]);

        Assert.True(run.Code == ExitCodes.Success, run.Error);
        string[] read = command[0] switch
        {
            "info" => [.. Pdf, .. Cells, .. Decks, .. Mail],
            "text" => [.. Pdf, .. Decks, .. Mail],
            "render" => [.. Pdf, .. Decks],
            "calc" => Books,
            "cells" => Cells,
            _ => Pdf,
        };
        if (command[0] is "info" or "attach")
        {
            Assert.All(read, e => Assert.Contains($"s-{e}.{e}", run.Text, StringComparison.Ordinal));
        }

        if (command.Contains("-o"))
        {
            string[] written = [.. Directory.GetFiles(_tool.PathOf("out")).Select(f => Path.GetFileNameWithoutExtension(f).Split('-')[1].Split('.')[0])];
            Assert.Equal(read.Order(StringComparer.Ordinal), written.Distinct().Order(StringComparer.Ordinal));
        }
    }

    private void WriteSamples()
    {
        Directory.CreateDirectory(_tool.PathOf("in"));
        _tool.Write("page.md", "# One\n"u8.ToArray());
        string Made(string extension)
        {
            string name = $"made.{extension}";
            if (!File.Exists(_tool.PathOf(name)))
            {
                ToolRun run = _tool.Run("convert", "page.md", "-o", name);
                Assert.True(run.Code == ExitCodes.Success, run.Error);
            }

            return _tool.PathOf(name);
        }

        Workbook book = Workbook.Create();
        book.Worksheets.Add("One")["A1"].Value = "x";
        book.Save(_tool.PathOf("book.xlsx"));
        book.Save(_tool.PathOf("book.ods"));
        using Egap.Pdf.PdfDocument pages = Egap.Pdf.PdfDocument.Open(Made("pdf"));
        Presentation deck = Presentation.FromPdf(pages);

        foreach (string e in Samples)
        {
            string target = _tool.PathOf($"in/s-{e}.{e}");
            switch (e)
            {
                case "pdf" or "rtf" or "odt" or "ott" or "fodt" or "fott" or "docx":
                    File.Copy(Made(e), target);
                    break;
                case "dotx" or "docm" or "dotm":
                    File.Copy(Made("docx"), target);
                    break;
                case "html" or "htm" or "xhtml":
                    Text("<!DOCTYPE html><html xmlns=\"http://www.w3.org/1999/xhtml\"><head><title>x</title></head><body><p>x</p></body></html>");
                    break;
                case "md" or "markdown" or "mdown" or "mkd" or "txt" or "text":
                    Text("x\n");
                    break;
                case "mht" or "mhtml":
                    Text("MIME-Version: 1.0\r\nContent-Type: multipart/related; boundary=\"b\"\r\n\r\n--b\r\nContent-Type: text/html\r\nContent-Location: http://example.invalid/\r\n\r\n<p>x</p>\r\n--b--\r\n");
                    break;
                case "eml":
                    Text("From: a@example.invalid\r\nTo: b@example.invalid\r\nSubject: x\r\n\r\nx\r\n");
                    break;
                case "emlx":
                    const string Message = "From: a@example.invalid\nSubject: x\n\nx\n";
                    Text($"{Message.Length}\n{Message}");
                    break;
                case "fo" or "xslfo" or "fob" or "xml":
                    Text("<fo:root xmlns:fo=\"http://www.w3.org/1999/XSL/Format\"><fo:layout-master-set><fo:simple-page-master master-name=\"p\"><fo:region-body/></fo:simple-page-master></fo:layout-master-set><fo:page-sequence master-reference=\"p\"><fo:flow flow-name=\"xsl-region-body\"><fo:block>x</fo:block></fo:flow></fo:page-sequence></fo:root>");
                    break;
                case "epub":
                    File.WriteAllBytes(target, Epub());
                    break;
                case "doc" or "dot":
                    File.Copy(Path.Combine(Tool.Files, "..", "fuzz-seeds", "doc", "own-reads-paragraphs-of-unicode-text.doc"), target);
                    break;
                case "mcw":
                    File.Copy(Path.Combine(Tool.Files, "macword", "w4-formats.bin"), target);
                    break;
                case "msg":
                    File.Copy(Path.Combine(Tool.Files, "email", "sample.msg"), target);
                    break;
                case "xlsx" or "xlsm" or "xltx" or "xltm":
                    File.Copy(_tool.PathOf("book.xlsx"), target);
                    break;
                case "ods":
                    File.Copy(_tool.PathOf("book.ods"), target);
                    break;
                case "csv":
                    Text("a,b\n1,2\n");
                    break;
                case "tsv" or "tab":
                    Text("a\tb\n1\t2\n");
                    break;
                case "ppt" or "pps" or "pot":
                    File.Copy(Path.Combine(Tool.Files, "..", "Egap.Presentations.Tests", "Oracle", "ppt", "d-text.ppt"), target);
                    break;
                case "pptx" or "pptm" or "ppsx" or "ppsm" or "potx" or "potm" or "odp" or "otp" or "fodp":
                    deck.Save(target);
                    break;
                case "png" or "jpg" or "jpeg" or "tif" or "tiff" or "webp":
                    ToolRun render = _tool.Run("render", "made.pdf", "--dpi", "20", "-o", $"{e}/s.{e}");
                    Assert.True(render.Code == ExitCodes.Success, render.Error);
                    File.Move(Directory.GetFiles(_tool.PathOf(e)).Single(), target);
                    break;
                case "gif":
                    File.WriteAllBytes(target, Convert.FromBase64String("R0lGODlhAQABAIAAAP///wAAACH5BAAAAAAALAAAAAABAAEAAAICRAEAOw=="));
                    break;
                case "bmp":
                    File.WriteAllBytes(target, Convert.FromBase64String("Qk06AAAAAAAAADYAAAAoAAAAAQAAAAEAAAABABgAAAAAAAQAAAATCwAAEwsAAAAAAAAAAAAA////AA=="));
                    break;
                case "djvu" or "djv":
                    File.Copy(Path.Combine(Tool.Files, "djvu", "book.djvu"), target);
                    break;
                case "ps" or "eps" or "epsf" or "epsi":
                    Text("%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 0 0 100 100\n10 10 moveto 90 90 lineto stroke showpage\n");
                    break;
                case "xps" or "oxps":
                    File.WriteAllBytes(target, ConvertTests.Xps(e == "oxps"));
                    break;
                default:
                    Assert.Fail($"No sample for .{e}.");
                    break;
            }

            void Text(string text) => File.WriteAllText(target, text);
        }
    }

    private static byte[] Epub()
    {
        using MemoryStream bytes = new();
        using (ZipArchive zip = new(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string text, CompressionLevel level = CompressionLevel.Fastest)
            {
                using Stream entry = zip.CreateEntry(name, level).Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }

            Add("mimetype", "application/epub+zip", CompressionLevel.NoCompression);
            Add("META-INF/container.xml", "<container version=\"1.0\" xmlns=\"urn:oasis:names:tc:opendocument:xmlns:container\"><rootfiles><rootfile full-path=\"book.opf\" media-type=\"application/oebps-package+xml\"/></rootfiles></container>");
            Add("book.opf", "<package xmlns=\"http://www.idpf.org/2007/opf\" version=\"3.0\" unique-identifier=\"id\"><metadata xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><dc:identifier id=\"id\">x</dc:identifier><dc:title>x</dc:title><dc:language>en</dc:language></metadata><manifest><item id=\"c\" href=\"c.xhtml\" media-type=\"application/xhtml+xml\"/></manifest><spine><itemref idref=\"c\"/></spine></package>");
            Add("c.xhtml", "<html xmlns=\"http://www.w3.org/1999/xhtml\"><head><title>x</title></head><body><p>x</p></body></html>");
        }

        return bytes.ToArray();
    }
}
