using System.Globalization;
using System.Text;
using System.Text.Json;

using Egap.Pdf;

namespace Egap.Cli.Tests;

/// <summary>A file, record or request that fails is reported with an exit code, and nothing is written over.</summary>
public sealed class FailureTests : IDisposable
{
    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Theory]
    [InlineData("{name}.pdf", "--name-field", "Name")]
    [InlineData("{name}.pdf", null, null)]
    [InlineData("{name}.docx", "--name-field", "Name")]
    public void MergeDataWritesNothingWhenTwoRecordsNameOneFile(string file, string? option, string? field)
    {
        Records("Name\nAnn Smith\nann smith\n");
        string[] named = option is null ? [] : [option, field!];
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS() && option is not null)
        {
            Records("Name\nAnn Smith\nAnn Smith\n");
        }

        ToolRun run = _tool.Run(["merge-data", "t.docx", "--data", "d.csv", "--each", "-o", "out/" + file, .. named]);

        Assert.Equal(ExitCodes.Failed, run.Code);
        Assert.False(Directory.Exists(_tool.PathOf("out")));
    }

    [Fact]
    public void MergeDataNamesAFieldNoRecordHas()
    {
        Records("Name\nAnn\nBo\n");

        ToolRun run = _tool.Run("merge-data", "t.docx", "--data", "d.csv", "--each", "--name-field", "name", "-o", "out/{name}-{index}.pdf");

        Assert.Equal(ExitCodes.Usage, run.Code);
        Assert.Contains("'name'", run.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("convert", "jan/report.md", "feb/report.md", "-o", "out/", "--to", "pdf")]
    [InlineData("convert", "a.md", "a.txt", "-o", "out/{name}.pdf")]
    [InlineData("run", "jan/report.pdf", "feb/report.pdf", "pages", "--rotate", "90", "+", "save", "out/{name}.pdf")]
    [InlineData("pages", "jan/report.pdf", "feb/report.pdf", "--rotate", "90", "-o", "out/")]
    public void TwoInputsNeverShareAnOutput(params string[] command)
    {
        foreach (string name in (string[])["jan/report", "feb/report", "a"])
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_tool.PathOf(name))!);
            _tool.Write(name + ".md", "# One\n"u8.ToArray());
            _tool.Write(name + ".txt", "One\n"u8.ToArray());
            Assert.Equal(ExitCodes.Success, _tool.Run("convert", name + ".md", "-o", name + ".pdf").Code);
        }

        ToolRun run = _tool.Run(command);

        Assert.Equal(ExitCodes.Usage, run.Code);
        Assert.Contains("the same file", run.Error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(_tool.PathOf("out")));
    }

    [Fact]
    public void ADeepOutlineReportSetsTheOutlineAgain()
    {
        Outline(40);
        ToolRun show = _tool.Run("metadata", "show", "deep.pdf", "--outline", "--json");
        Assert.Equal(ExitCodes.Success, show.Code);
        _tool.Write("outline.json", Encoding.UTF8.GetBytes(show.Text));

        ToolRun set = _tool.Run("metadata", "set", "deep.pdf", "--outline", "outline.json", "-o", "set.pdf");

        Assert.True(set.Code == ExitCodes.Success, set.Error);
        using PdfDocument document = PdfDocument.Open(_tool.PathOf("set.pdf"));
        Assert.Equal(40, document.Outline.GetAllItems().Count);
    }

    [Theory]
    [InlineData("convert", "broken.djvu", "-o", "out.pdf")]
    [InlineData("convert", "broken.png", "-o", "out.pdf")]
    [InlineData("stamp", "a.pdf", "--image", "notes.txt", "--width", "40mm", "-o", "out.pdf")]
    [InlineData("pdfx", "convert", "a.pdf", "--icc", "notes.txt", "-o", "out.pdf")]
    public void ADamagedFileIsAnErrorNotACrash(params string[] command)
    {
        Plain();
        _tool.Write("broken.djvu", []);
        _tool.Write("broken.png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0]);
        _tool.Write("notes.txt", "not an image"u8.ToArray());

        ToolRun run = _tool.Run(command);

        Assert.Equal(ExitCodes.Failed, run.Code);
        Assert.StartsWith("egap: error:", run.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("wrong")]
    [InlineData(null)]
    public void AWrongCertificatePasswordIsAnError(string? password)
    {
        Plain();
        Certificate();
        _tool.Environment["CERT"] = password ?? string.Empty;

        ToolRun run = _tool.Run("sign", "a.pdf", "-o", "out.pdf", "--cert", "me.pfx", "--cert-password-env", "CERT");

        Assert.Equal(ExitCodes.Failed, run.Code);
        Assert.Contains("me.pfx", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnreachableTimestampAuthorityFailsEachFile()
    {
        Plain();
        File.Copy(_tool.PathOf("a.pdf"), _tool.PathOf("b.pdf"));
        Certificate();
        _tool.Environment["CERT"] = "pfx-secret";

        // Nothing listens on port 1 of this computer.
        ToolRun run = _tool.Run("sign", "a.pdf", "b.pdf", "-o", "out/", "--cert", "me.pfx", "--cert-password-env", "CERT", "--level", "b-t", "--timestamp", "http://127.0.0.1:1/");

        Assert.Equal(ExitCodes.Failed, run.Code);
        Assert.Contains("2 files: 0 done, 2 failed", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void ConvertReportsWhatReadingADocumentLeftOut()
    {
        _tool.Write("a.rtf", @"{\rtf1\ansi Hello {\object\objemb{\*\objclass Equation.3}{\*\objdata 0105}} world\par}"u8.ToArray());

        ToolRun run = _tool.Run("convert", "a.rtf", "-o", "out.docx");

        Assert.Equal(ExitCodes.Success, run.Code);
        Egap.Documents.Document.Load(_tool.PathOf("a.rtf"), out var warnings);
        Assert.NotEmpty(warnings);
        foreach (var warning in warnings)
        {
            Assert.Contains(warning.Message, run.Error, StringComparison.Ordinal);
        }
    }

    private void Plain()
    {
        _tool.Write("a.md", "# One\n"u8.ToArray());
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "a.md", "-o", "a.pdf").Code);
    }

    private void Certificate()
    {
        using var key = System.Security.Cryptography.RSA.Create(2048);
        System.Security.Cryptography.X509Certificates.CertificateRequest request = new("CN=Me", key, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        _tool.Write("me.pfx", certificate.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pfx, "pfx-secret"));
    }

    private void Records(string csv)
    {
        _tool.Write("t.md", "# Letter\n"u8.ToArray());
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "t.md", "-o", "t.docx").Code);
        _tool.Write("d.csv", Encoding.UTF8.GetBytes(csv));
    }

    private void Outline(int depth)
    {
        using PdfDocument document = PdfDocument.Create();
        document.Pages.AddBlank();
        PdfOutlineItem item = document.Outline.Add("item 1");
        for (int level = 2; level <= depth; level++)
        {
            item = item.Add(string.Create(CultureInfo.InvariantCulture, $"item {level}"));
        }

        document.Save(_tool.PathOf("deep.pdf"));
    }
}
