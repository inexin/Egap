using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

using Egap.Cli.Host;
using Egap.Documents;
using Egap.Pdf;
using Egap.Spreadsheets;

namespace Egap.Cli.Tests;

/// <summary>Options, inputs and failures the commands report or honour as their help says.</summary>
public sealed class CommandHandlingTests : IDisposable
{
    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Theory]
    [InlineData("extract")]
    [InlineData("remove")]
    public void AttachTakesTheNameAttachListShows(string verb)
    {
        MakePdf("a.pdf");
        using (PdfDocument document = PdfDocument.Open(File.ReadAllBytes(_tool.PathOf("a.pdf"))))
        {
            document.Attachments.Add("Untitled 1", "a,b"u8).FileSpecification["UF"] = PdfString.FromText("data.csv");
            document.Save(_tool.PathOf("a.pdf"));
        }

        ToolRun run = _tool.Run("attach", verb, "a.pdf", "--name", "data.csv", "-o", verb == "extract" ? "out" : "out.pdf");

        Assert.True(run.Code == ExitCodes.Success, run.Error);
        if (verb == "extract")
        {
            Assert.True(File.Exists(_tool.PathOf("out/data.csv")));
        }
        else
        {
            using PdfDocument after = PdfDocument.Open(_tool.PathOf("out.pdf"));
            Assert.Empty(after.Attachments);
        }
    }

    [Theory]
    [InlineData("--trust")]
    [InlineData("--extra")]
    public void VerifyNamesAFileThatIsNoCertificate(string option)
    {
        MakePdf("a.pdf");
        _tool.Write("notes.txt", "no certificate"u8.ToArray());

        ToolRun run = _tool.Run("verify", "a.pdf", option, "notes.txt");

        Assert.Equal(ExitCodes.Failed, run.Code);
        Assert.Contains("notes.txt", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void ConvertFromPdfKeepsToTheLimitGiven()
    {
        _tool.Write("long.md", Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("A line of text to read.\n\n", 400))));
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "long.md", "-o", "long.pdf").Code);

        ToolRun run = _tool.Run("convert", "long.pdf", "-o", "long.docx", "--limit", "decoded=4KB");

        Assert.Equal(ExitCodes.Limit, run.Code);
        Assert.False(File.Exists(_tool.PathOf("long.docx")));
    }

    [Theory]
    [InlineData("deck.pptx", "-o", "out.odp")]
    [InlineData("deck.pptx", "-o", "slide-{page}.svg")]
    public void ASettingADeckOutputDoesNotTakeIsAUsageError(params string[] command)
    {
        _tool.Write("deck.pptx", []);

        ToolRun run = _tool.Run(["convert", .. command, "--set", "language=en"]);

        Assert.Equal(ExitCodes.Usage, run.Code);
        Assert.Contains("--set", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void FormListValuesOfListBoxesFillTheFormAgain()
    {
        MakePdf("a.pdf");
        using (PdfDocument document = PdfDocument.Open(File.ReadAllBytes(_tool.PathOf("a.pdf"))))
        {
            document.Form.AddListBox("none", 0, new PdfRectangle(50, 50, 200, 120), ["red", "green", "blue"]);
            document.Form.AddListBox("two", 0, new PdfRectangle(50, 150, 200, 220), ["red", "green", "blue, dark"], multiSelect: true).Select("red", "blue, dark");
            document.Save(_tool.PathOf("form.pdf"));
        }

        ToolRun list = _tool.Run("form", "list", "form.pdf", "--json");
        _tool.Write("values.json", Encoding.UTF8.GetBytes(list.Text));
        ToolRun fill = _tool.Run("form", "fill", "form.pdf", "--data", "values.json", "-o", "filled.pdf");

        Assert.True(fill.Code == ExitCodes.Success, fill.Error);
        using PdfDocument filled = PdfDocument.Open(_tool.PathOf("filled.pdf"));
        Assert.True(filled.Form.TryGetField("none", out PdfField none));
        Assert.Empty(((PdfListBoxField)none).Values);
        Assert.True(filled.Form.TryGetField("two", out PdfField two));
        Assert.Equal(["red", "blue, dark"], ((PdfListBoxField)two).Values);

        _tool.Write("null.json", """{ "none": null }"""u8.ToArray());
        ToolRun cleared = _tool.Run("form", "fill", "form.pdf", "--data", "null.json", "-o", "cleared.pdf");
        Assert.True(cleared.Code == ExitCodes.Success, cleared.Error);
    }

    [Fact]
    public void InfoJsonWritesAPageWhoseSizeIsNoNumber()
    {
        MakePdf("good.pdf");
        using (PdfDocument document = PdfDocument.Open(File.ReadAllBytes(_tool.PathOf("good.pdf"))))
        {
            document.Pages[0].Dictionary["MediaBox"] = new PdfArray { new PdfReal(-1e308), new PdfInteger(0), new PdfReal(1e308), new PdfInteger(100) };
            document.Pages[0].Dictionary.Remove(PdfName.Get("CropBox"));
            document.Save(_tool.PathOf("huge.pdf"));
        }

        ToolRun run = _tool.Run("info", "good.pdf", "huge.pdf", "--json");

        Assert.True(run.Code == ExitCodes.Success, run.Error);
        using JsonDocument json = JsonDocument.Parse(run.Text);
        Assert.Equal(2, json.RootElement.GetProperty("files").GetArrayLength());
    }

    [Fact]
    public void MetadataSetKeepsAClosedOutlineItemClosed()
    {
        MakePdf("a.pdf");
        _tool.Write("outline.json", """{ "egap-outline": 1, "items": [ { "title": "A", "page": 1, "children": [ { "title": "B", "page": 1 } ] } ] }"""u8.ToArray());

        ToolRun run = _tool.Run("metadata", "set", "a.pdf", "--outline", "outline.json", "-o", "set.pdf");

        Assert.True(run.Code == ExitCodes.Success, run.Error);
        using PdfDocument document = PdfDocument.Open(_tool.PathOf("set.pdf"));
        Assert.False(document.Outline.Children[0].IsOpen);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<x:xmpmeta")]
    public void MetadataSetNamesAnXmpFileThatIsNotXml(string packet)
    {
        MakePdf("a.pdf");
        _tool.Write("packet.xml", Encoding.UTF8.GetBytes(packet));

        ToolRun run = _tool.Run("metadata", "set", "a.pdf", "--xmp", "packet.xml", "-o", "b.pdf");

        Assert.Equal(ExitCodes.Usage, run.Code);
        Assert.Contains("packet.xml", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void OcrWarnsOfAPageTheProgramFailedOn()
    {
        MakePdf("one.pdf");
        Assert.Equal(ExitCodes.Success, _tool.Run("merge", "one.pdf", "one.pdf", "-o", "two.pdf").Code);
        // The program gives a page of text the first time and fails after that.
        _tool.Write("page.hocr", """<html><body><div class="ocr_page" title="bbox 0 0 100 100"><span class="ocrx_word" title="bbox 10 10 60 30; x_wconf 90">word</span></div></body></html>"""u8.ToArray());
        string command;
        if (OperatingSystem.IsWindows())
        {
            _tool.Write("engine.cmd", Encoding.ASCII.GetBytes("@echo off\r\nif exist \"%~dp0once\" exit /b 1\r\ntype nul > \"%~dp0once\"\r\ntype \"%~dp0page.hocr\"\r\nexit /b 0\r\n"));
            command = $"cmd /c \"{_tool.PathOf("engine.cmd")}\" {{image}}";
        }
        else
        {
            _tool.Write("engine.sh", Encoding.ASCII.GetBytes("if [ -e \"$(dirname \"$0\")/once\" ]; then exit 1; fi\n: > \"$(dirname \"$0\")/once\"\ncat \"$(dirname \"$0\")/page.hocr\"\n"));
            command = $"sh \"{_tool.PathOf("engine.sh")}\" {{image}}";
        }

        ToolRun run = _tool.Run("ocr", "two.pdf", "--mode", "force", "--pdfa", "none", "--page-jobs", "1", "--engine-command", command, "-o", "read.pdf");

        Assert.True(run.Code == ExitCodes.Success, run.Error);
        Assert.Contains("failed", run.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--text", "Smyth")]
    [InlineData("--regex", "\\d{9}")]
    public void RedactWarnsWhenASearchMatchesNothing(string option, string search)
    {
        MakePdf("a.pdf");

        ToolRun run = _tool.Run("redact", "a.pdf", option, search, "-o", "out.pdf");

        Assert.True(run.Code == ExitCodes.Success, run.Error);
        Assert.Contains("matched nothing", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void ASearchThatRunsTooLongFailsTheFile()
    {
        _tool.Write("long.md", Encoding.UTF8.GetBytes(new string('a', 40) + "b\n"));
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "long.md", "-o", "long.pdf").Code);

        ToolRun run = RunWith(session => session.RegexTimeout = TimeSpan.FromMilliseconds(200), "redact", "long.pdf", "--regex", "(a|aa)+$", "-o", "out.pdf");

        Assert.Equal(ExitCodes.Failed, run.Code);
        Assert.Contains("--regex", run.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(_tool.PathOf("out.pdf")));
    }

    [Fact]
    public void SigningDoesNotBreakACertificationUnasked()
    {
        MakePdf("a.pdf");
        using (RSA key = RSA.Create(2048))
        {
            CertificateRequest request = new("CN=CLI Test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using X509Certificate2 certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
            _tool.Write("me.pfx", certificate.Export(X509ContentType.Pfx, "pfx-secret"));
        }

        _tool.Environment["CERT_PASSWORD"] = "pfx-secret";
        string[] sign = ["--cert", "me.pfx", "--cert-password-env", "CERT_PASSWORD"];
        Assert.Equal(ExitCodes.Success, _tool.Run(["sign", "a.pdf", "-o", "certified.pdf", "--certify", "no-changes", .. sign]).Code);

        ToolRun run = _tool.Run(["sign", "certified.pdf", "-o", "twice.pdf", .. sign]);

        Assert.Equal(ExitCodes.Failed, run.Code);
        Assert.Contains("--allow-invalidating-signatures", run.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(_tool.PathOf("twice.pdf")));
        Assert.Equal(ExitCodes.Success, _tool.Run(["sign", "certified.pdf", "-o", "twice.pdf", "--allow-invalidating-signatures", .. sign]).Code);
    }

    [Theory]
    [InlineData("out.xlsx")]
    [InlineData("out.csv")]
    public void AnEncryptedDocumentsTablesAreReadWithThePassword(string output)
    {
        Document document = new();
        DocumentBuilder builder = new(document);
        builder.StartTable();
        builder.InsertCell();
        builder.Write("cell");
        builder.EndRow();
        builder.EndTable();
        DocxFormat.Save(document, _tool.PathOf("locked.docx"), new DocxSaveOptions { Password = "secret" });
        _tool.Environment["P"] = "secret";

        ToolRun run = _tool.Run("convert", "locked.docx", "-o", output, "--password-env", "P");

        Assert.True(run.Code == ExitCodes.Success, run.Error);
        Assert.True(File.Exists(_tool.PathOf(output)));
    }

    [Theory]
    [InlineData("out.pdf")]
    [InlineData("out.csv")]
    [InlineData("out.ods")]
    [InlineData("out-{page}.png")]
    public void AnEncryptedWorkbookIsOpenedWithThePassword(string output)
    {
        Workbook book = Workbook.Create();
        book.Worksheets.Add("One")["A1"].Value = "cell";
        book.Save(_tool.PathOf("locked.xlsx"), new WorkbookSaveOptions { Password = "secret" });
        _tool.Environment["P"] = "secret";

        ToolRun run = _tool.Run("convert", "locked.xlsx", "-o", output, "--password-env", "P");

        Assert.True(run.Code == ExitCodes.Success, run.Error);
        ToolRun info = _tool.Run("info", "locked.xlsx", "--password-env", "P");
        Assert.True(info.Code == ExitCodes.Success, info.Error);
    }

    [Theory]
    [InlineData("calc", "books", "-r", "-o", "out/")]
    [InlineData("cells", "books", "--recursive", "--range", "One!A1")]
    [InlineData("convert", "books", "-r", "--to", "csv", "-o", "out/")]
    public void RecursiveTakesWorkbooks(params string[] command)
    {
        Workbook book = Workbook.Create();
        book.Worksheets.Add("One")["A1"].Value = "cell";
        Directory.CreateDirectory(_tool.PathOf("books/sub"));
        book.Save(_tool.PathOf("books/sub/a.xlsx"));
        if (command[0] != "convert")
        {
            // A file these two do not read is passed over, not failed.
            _tool.Write("books/readme.md", "# Books\n"u8.ToArray());
        }

        ToolRun run = _tool.Run(command);

        Assert.True(run.Code == ExitCodes.Success, run.Error);
        Assert.Contains("cell", command[0] == "cells" ? run.Text : string.Concat(Directory.GetFiles(_tool.PathOf("out")).Select(f => f.EndsWith(".csv", StringComparison.Ordinal) ? File.ReadAllText(f) : "cell")), StringComparison.Ordinal);
    }

    [Fact]
    public void RecursiveTakesEveryDocumentConvertReads()
    {
        Directory.CreateDirectory(_tool.PathOf("docs"));
        _tool.Write("docs/a.rtf", "{\\rtf1 One\\par}"u8.ToArray());

        ToolRun run = _tool.Run("convert", "docs", "-r", "--to", "txt", "-o", "out/");

        Assert.True(run.Code == ExitCodes.Success, run.Error);
        Assert.True(File.Exists(_tool.PathOf("out/a.txt")));
    }

    [Theory]
    [InlineData("stamp", "report.pdf", "--text", "{file}", "--in-place")]
    [InlineData("run", "report.pdf", "--in-place", "stamp", "--text", "{file}", "+", "save", "report.pdf")]
    [InlineData("convert", "report.md", "-o", "report.pdf", "--text", "{file}")]
    public void TheFilePlaceholderNamesTheInput(params string[] command)
    {
        _tool.Write("report.md", "Body\n"u8.ToArray());
        if (command[0] != "convert")
        {
            Assert.Equal(ExitCodes.Success, _tool.Run("convert", "report.md", "-o", "report.pdf").Code);
        }

        ToolRun run = _tool.Run(command);

        Assert.True(run.Code == ExitCodes.Success, run.Error);
        Assert.Contains(command[0] == "convert" ? "report.md" : "report.pdf", _tool.Run("text", "report.pdf", "-o", "-").Text + Encoding.UTF8.GetString(_tool.Run("text", "report.pdf", "-o", "-").Bytes), StringComparison.Ordinal);
    }

    [Fact]
    public void AnSvgImageIsStamped()
    {
        MakePdf("a.pdf");
        _tool.Write("logo.svg", """<svg xmlns="http://www.w3.org/2000/svg" width="40" height="20"><rect width="40" height="20" fill="#c00"/></svg>"""u8.ToArray());

        ToolRun run = _tool.Run("stamp", "a.pdf", "--image", "logo.svg", "--width", "40mm", "-o", "out.pdf");

        Assert.True(run.Code == ExitCodes.Success, run.Error);
    }

    [Fact]
    public async Task PasswordQuestionsComeOneAtATime()
    {
        StringWriter written = new() { NewLine = "\n" };
        TextWriter error = TextWriter.Synchronized(written);
        using SemaphoreSlim secondAsked = new(0);
        using ManualResetEventSlim firstReading = new();
        CancellationToken token = TestContext.Current.CancellationToken;

        int firstKeys = 0;
        Task<string> first = Task.Run(
            () => SecretOptions.Ask(error, "one", () =>
            {
                firstReading.Set();
                if (firstKeys++ == 0)
                {
                    // Holds the first question open while the second is asked.
                    secondAsked.Wait(TimeSpan.FromMilliseconds(500), token);
                    return new ConsoleKeyInfo('a', ConsoleKey.A, false, false, false);
                }

                return new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false);
            }),
            token);
        firstReading.Wait(token);
        Task<string> second = Task.Run(
            () => SecretOptions.Ask(error, "two", () =>
            {
                secondAsked.Release();
                return new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false);
            }),
            token);

        Assert.Equal("a", await first);
        await second;
        Assert.Equal("one: \ntwo: \n", written.ToString());
    }

    [Fact]
    [Trait("Category", "Timing")]
    public async Task AResourceThatNeverEndsIsLeftOut()
    {
        TcpListener server = new(IPAddress.Loopback, 0);
        server.Start();
        CancellationToken token = TestContext.Current.CancellationToken;
        TcpClient? held = null;
        Task serving = Task.Run(
            async () =>
            {
                held = await server.AcceptTcpClientAsync(token);
                NetworkStream stream = held.GetStream();
                _ = await stream.ReadAsync(new byte[4096], token);
                await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 1000\r\nContent-Type: image/png\r\n\r\n"u8.ToArray(), token);
            },
            token);
        try
        {
            _tool.Write("page.html", Encoding.UTF8.GetBytes($"<p>Text</p><img src=\"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/slow.png\">"));

            Task<ToolRun> run = Task.Run(() => RunWith(session => session.FetchTimeout = TimeSpan.FromSeconds(1), "convert", "page.html", "-o", "page.pdf", "--allow-network"), token);
            ToolRun done = await run.WaitAsync(TimeSpan.FromSeconds(30), token);

            Assert.True(done.Code == ExitCodes.Success, done.Error);
            Assert.Contains("took longer", done.Error, StringComparison.Ordinal);
        }
        finally
        {
            held?.Dispose();
            server.Stop();
        }
    }

    private ToolRun RunWith(Action<EgapSession> setup, params string[] args)
    {
        StringWriter text = new() { NewLine = "\n" };
        StringWriter error = new() { NewLine = "\n" };
        CliConsole console = new(() => new MemoryStream(), () => new MemoryStream(), text, TextWriter.Synchronized(error));
        int code = Cli.Run(args, console, _tool.Folder, _ => null, session => setup((EgapSession)session));
        return new ToolRun(code, text.ToString(), [], error.ToString());
    }

    private void MakePdf(string name)
    {
        _tool.Write("page.md", "# Smith\n"u8.ToArray());
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "page.md", "-o", name).Code);
    }
}
