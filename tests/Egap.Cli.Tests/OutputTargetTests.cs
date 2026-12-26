using System.Text;

using Egap.Pdf;
using Egap.Spreadsheets;

namespace Egap.Cli.Tests;

/// <summary>No output replaces an input or another output of the same run.</summary>
public sealed class OutputTargetTests : IDisposable
{
    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Theory]
    [InlineData("stamp", "a.pdf", "a-2.pdf", "--watermark", "X", "-o", "{name}-2.pdf", "-j", "1")]
    [InlineData("pages", "a.pdf", "a-2.pdf", "--rotate", "90", "-o", "{name}-2.pdf", "-j", "1")]
    [InlineData("run", "a.pdf", "a-2.pdf", "-j", "1", "pages", "--rotate", "90", "+", "save", "{name}-2.pdf")]
    [InlineData("run", "a.pdf", "a-2.pdf", "--in-place", "-j", "1", "pages", "--rotate", "90", "+", "save", "{name}-2.pdf")]
    public void AnOutputNeverReplacesAnotherInput(params string[] command)
    {
        MakePdf("a.pdf");
        MakePdf("a-2.pdf");
        byte[] other = Bytes("a-2.pdf");

        ToolRun run = _tool.Run(command);

        Assert.Equal(ExitCodes.Usage, run.Code);
        Assert.Contains("is the input", run.Error, StringComparison.Ordinal);
        Assert.Equal(other, Bytes("a-2.pdf"));
    }

    [Fact]
    public void AttachExtractKeepsBothFilesOfOneName()
    {
        TwoAttachmentsNamed("a.pdf", "report.txt");

        ToolRun run = _tool.Run("attach", "extract", "a.pdf", "-o", "out");

        Assert.True(run.Code == ExitCodes.Success, run.Error);
        Assert.Equal("one", File.ReadAllText(_tool.PathOf("out/report.txt")));
        Assert.Equal("two", File.ReadAllText(_tool.PathOf("out/report-2.txt")));
        Assert.Contains("report-2.txt", run.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("attach", "extract")]
    [InlineData("portfolio", "extract")]
    public void ExtractNeverReplacesItsInput(string command, string verb)
    {
        MakePdf("in.pdf");
        using (PdfDocument document = PdfDocument.Open(Bytes("in.pdf")))
        {
            document.Attachments.Add("in.pdf", "not a PDF"u8);
            document.Save(_tool.PathOf("in.pdf"));
        }

        byte[] before = Bytes("in.pdf");

        ToolRun run = _tool.Run(command, verb, "in.pdf", "-o", ".");

        Assert.Equal(ExitCodes.Failed, run.Code);
        Assert.Contains("is the input", run.Error, StringComparison.Ordinal);
        Assert.Equal(before, Bytes("in.pdf"));
    }

    [Theory]
    [InlineData("--data", "d.csv", "-o", "t.docx")]
    [InlineData("--data", "d.csv", "--each", "--name-field", "Name", "-o", "{name}.docx")]
    public void MergeDataNeverReplacesItsTemplate(params string[] options)
    {
        _tool.Write("t.md", "Hello\n"u8.ToArray());
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "t.md", "-o", "t.docx").Code);
        _tool.Write("d.csv", "Name\nt\n"u8.ToArray());
        byte[] before = Bytes("t.docx");

        ToolRun run = _tool.Run(["merge-data", "t.docx", .. options]);

        Assert.Equal(ExitCodes.Usage, run.Code);
        Assert.Contains("is the input", run.Error, StringComparison.Ordinal);
        Assert.Equal(before, Bytes("t.docx"));
    }

    [Theory]
    [InlineData("attach", "add", "a.pdf", "--file", "jan/r.txt", "--file", "feb/r.txt", "-o", "out.pdf")]
    [InlineData("portfolio", "create", "a.pdf", "--file", "jan/r.txt", "--file", "feb/r.txt", "-o", "out.pdf")]
    [InlineData("portfolio", "create", "a.pdf", "--file", "x/=jan/r.txt", "--file", "x=feb/r.txt", "-o", "out.pdf")]
    public void TwoFilesOfOneNameAreRefused(params string[] command)
    {
        MakePdf("a.pdf");
        _tool.Write("jan/r.txt", "jan"u8.ToArray());
        _tool.Write("feb/r.txt", "feb"u8.ToArray());

        ToolRun run = _tool.Run(command);

        Assert.Equal(ExitCodes.Usage, run.Code);
        Assert.Contains("r.txt", run.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(_tool.PathOf("out.pdf")));
    }

    [Fact]
    public void EverySheetGetsItsOwnCsvFile()
    {
        Workbook book = Workbook.Create();
        book.Worksheets.Add("<18")["A1"].Value = "young";
        book.Worksheets.Add(">18")["A1"].Value = "old";
        book.Save(_tool.PathOf("ages.xlsx"));

        ToolRun run = _tool.Run("convert", "ages.xlsx", "-o", "ages.csv");

        Assert.True(run.Code == ExitCodes.Success, run.Error);
        Assert.Equal("young", File.ReadAllText(_tool.PathOf("ages-_18.csv")).Trim());
        Assert.Equal("old", File.ReadAllText(_tool.PathOf("ages-_18-2.csv")).Trim());
    }

    private byte[] Bytes(string name) => File.ReadAllBytes(_tool.PathOf(name));

    private void MakePdf(string name)
    {
        _tool.Write("page.md", "# One\n"u8.ToArray());
        Directory.CreateDirectory(Path.GetDirectoryName(_tool.PathOf(name))!);
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "page.md", "-o", name).Code);
    }

    private void TwoAttachmentsNamed(string pdf, string name)
    {
        MakePdf(pdf);
        using PdfDocument document = PdfDocument.Open(Bytes(pdf));
        document.Attachments.Add("first", Encoding.UTF8.GetBytes("one")).FileSpecification["UF"] = PdfString.FromText(name);
        document.Attachments.Add("second", Encoding.UTF8.GetBytes("two")).FileSpecification["UF"] = PdfString.FromText(name);
        document.Save(_tool.PathOf(pdf));
    }
}
