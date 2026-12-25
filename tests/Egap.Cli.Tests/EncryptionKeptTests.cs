using System.Text;

using Egap.Pdf;

namespace Egap.Cli.Tests;

/// <summary>What egap makes from an encrypted PDF keeps the encryption, or nothing is written.</summary>
public sealed class EncryptionKeptTests : IDisposable
{
    private readonly Tool _tool = new();

    public EncryptionKeptTests()
    {
        _tool.Environment["PW"] = "open";
    }

    public void Dispose() => _tool.Dispose();

    [Theory]
    [InlineData("impose", "locked.pdf", "--nup", "2x1", "-o", "out.pdf")]
    [InlineData("run", "locked.pdf", "impose", "--nup", "2x1", "+", "save", "out.pdf")]
    [InlineData("split", "locked.pdf", "-o", "out.pdf")]
    [InlineData("merge", "plain.pdf", "locked.pdf", "-o", "out.pdf")]
    [InlineData("run", "plain.pdf", "append", "locked-open.pdf", "+", "save", "out.pdf")]
    [InlineData("ocr", "locked.pdf", "--engine-command", "no-such-program {image} {output}", "-o", "out.pdf")]
    [InlineData("ocr", "locked.pdf", "--engine-command", "no-such-program {image} {output}", "--pdfa", "2b", "-o", "out.pdf")]
    public void AnOutputThatWouldNotBeEncryptedIsNotWritten(params string[] command)
    {
        Make("plain.pdf", null);
        Make("locked.pdf", PdfEncryption.Aes256("open", "owner", PdfPermissions.Print));
        Make("locked-open.pdf", PdfEncryption.Aes256(string.Empty, "owner", PdfPermissions.Print));

        ToolRun run = _tool.Run(WithPassword(command));

        Assert.Equal(ExitCodes.Failed, run.Code);
        Assert.Contains("encrypted", run.Error, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_tool.Folder, "out*"));
    }

    [Theory]
    [InlineData("run", "locked.pdf", "decrypt", "+", "impose", "--nup", "2x1", "+", "save", "out.pdf")]
    [InlineData("run", "locked.pdf", "impose", "--nup", "2x1", "+", "decrypt", "+", "save", "out.pdf")]
    public void ADecryptStepRemovesTheEncryption(params string[] command)
    {
        Make("locked.pdf", PdfEncryption.Aes256("open", "owner", PdfPermissions.All));

        ToolRun run = _tool.Run(WithPassword(command));

        Assert.Equal(ExitCodes.Success, run.Code);
        using PdfDocument output = PdfDocument.Open(_tool.PathOf("out.pdf"));
        Assert.False(output.IsEncrypted);
    }

    [Fact]
    public void AnEncryptStepEncryptsAnImposedFile()
    {
        Make("locked.pdf", PdfEncryption.Aes256("open", "owner", PdfPermissions.All));
        _tool.Environment["NEW"] = "new-owner";

        ToolRun run = _tool.Run(WithPassword(["run", "locked.pdf", "impose", "--nup", "2x1", "+", "encrypt", "--user-password-env", "PW", "--owner-password-env", "NEW", "+", "save", "out.pdf"]));

        Assert.Equal(ExitCodes.Success, run.Code);
        using PdfDocument output = PdfDocument.Open(_tool.PathOf("out.pdf"), new PdfReadOptions { Password = "open" });
        Assert.True(output.IsEncrypted);
    }

    [Fact]
    public void ARepeatedPageKeepsEncryptionAndInformation()
    {
        Make("locked.pdf", PdfEncryption.Aes256("open", "owner", PdfPermissions.Print));

        ToolRun run = _tool.Run("pages", "locked.pdf", "--select", "1,1,2", "-o", "out.pdf", "--password-env", "PW");

        Assert.Equal(ExitCodes.Success, run.Code);
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(_tool.PathOf("out.pdf")).Dispose());
        using PdfDocument output = PdfDocument.Open(_tool.PathOf("out.pdf"), new PdfReadOptions { Password = "open" });
        Assert.Equal(PdfPermissions.Print, output.Permissions);
        Assert.Equal("Plans", output.Metadata.Title);
        Assert.Equal(["One", "One", "Two"], output.Pages.Select(page => page.ExtractText().Trim()));
    }

    [Fact]
    public void ARepeatedPageStopsAtASignatureWithoutTheFlag()
    {
        string signed = _tool.Copy("signatures/pyhanko-bb-rsa.pdf");

        ToolRun run = _tool.Run("pages", signed, "--select", "1,1", "-o", "out.pdf");

        Assert.Equal(ExitCodes.Failed, run.Code);
        Assert.Contains("--allow-invalidating-signatures", run.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(_tool.PathOf("out.pdf")));
        Assert.Equal(ExitCodes.Success, _tool.Run("pages", signed, "--select", "1,1", "-o", "out.pdf", "--allow-invalidating-signatures").Code);
        using PdfDocument output = PdfDocument.Open(_tool.PathOf("out.pdf"));
        Assert.Equal(2, output.Pages.Count);
        Assert.Single(output.Signatures);
    }

    [Fact]
    public void ARepeatedFormPageGetsFieldsOfItsOwn()
    {
        using (PdfDocument form = PdfDocument.Create())
        {
            form.Pages.AddBlank();
            form.Form.AddTextField("name", 0, new PdfRectangle(50, 700, 250, 720));
            form.Save(_tool.PathOf("form.pdf"));
        }

        ToolRun run = _tool.Run("pages", "form.pdf", "--select", "1,1", "-o", "out.pdf");

        Assert.Equal(ExitCodes.Success, run.Code);
        using PdfDocument output = PdfDocument.Open(_tool.PathOf("out.pdf"));
        Assert.Equal(["name", "name_2"], output.Form.Select(field => field.PartialName).Order(StringComparer.Ordinal));
    }

    /// <summary>The command with the password option where it takes it: run's own options come before its steps.</summary>
    private static string[] WithPassword(string[] command) => [command[0], "--password-env", "PW", .. command[1..]];

    /// <summary>A two-page PDF with a title, encrypted as given.</summary>
    private void Make(string name, PdfEncryption? encryption)
    {
        _tool.Write("make.md", Encoding.UTF8.GetBytes("# One\n"));
        _tool.Write("make2.md", Encoding.UTF8.GetBytes("# Two\n"));
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "make.md", "make2.md", "-o", "{name}.pdf").Code);
        Assert.Equal(ExitCodes.Success, _tool.Run("merge", "make.pdf", "make2.pdf", "-o", "two.pdf").Code);
        using PdfDocument document = PdfDocument.Open(_tool.PathOf("two.pdf"));
        document.Metadata.Title = "Plans";
        document.Save(_tool.PathOf(name), PdfSaveOptions.Default with { Mode = PdfSaveMode.Rewrite, Encryption = encryption ?? PdfEncryption.Keep });
    }
}
