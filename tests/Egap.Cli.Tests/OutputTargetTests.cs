using System.Text;

using Egap.Cli.Host;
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

    [Theory]
    [InlineData("attach")]
    [InlineData("portfolio")]
    public void ExtractNeverReplacesItsInput(string command)
    {
        MakePdf("in.pdf");
        using (PdfDocument document = PdfDocument.Open(Bytes("in.pdf")))
        {
            document.Attachments.Add("in.pdf", "not a PDF"u8);
            document.Save(_tool.PathOf("in.pdf"));
        }

        byte[] before = Bytes("in.pdf");

        ToolRun run = _tool.Run(command, "extract", "in.pdf", "-o", ".");

        Assert.True(run.Code == ExitCodes.Success, run.Error);
        Assert.Equal(before, Bytes("in.pdf"));
        Assert.Equal("not a PDF", File.ReadAllText(_tool.PathOf("in-2.pdf")));
        Assert.Contains("in-2.pdf", run.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("attach")]
    [InlineData("portfolio")]
    public void ExtractKeepsFilesAlreadyThere(string command)
    {
        MakePdf("a.pdf");
        using (PdfDocument document = PdfDocument.Open(Bytes("a.pdf")))
        {
            document.Attachments.Add("report.txt", "new"u8);
            document.Save(_tool.PathOf("a.pdf"));
        }

        _tool.Write("out/report.txt", "mine"u8.ToArray());
        _tool.Write("out/report-2.txt", "also mine"u8.ToArray());

        ToolRun run = _tool.Run(command, "extract", "a.pdf", "-o", "out");

        Assert.True(run.Code == ExitCodes.Success, run.Error);
        Assert.Equal("mine", File.ReadAllText(_tool.PathOf("out/report.txt")));
        Assert.Equal("also mine", File.ReadAllText(_tool.PathOf("out/report-2.txt")));
        Assert.Equal("new", File.ReadAllText(_tool.PathOf("out/report-3.txt")));
        Assert.Contains("report-3.txt", run.Error, StringComparison.Ordinal);
        Assert.Equal(3, Directory.GetFiles(_tool.PathOf("out")).Length);
    }

    [Theory]
    [InlineData("attach")]
    [InlineData("portfolio")]
    public void ExtractKeepsBothFilesOfOneName(string command)
    {
        TwoAttachmentsNamed("a.pdf", "report.txt");

        ToolRun run = _tool.Run(command, "extract", "a.pdf", "-o", "out");

        Assert.True(run.Code == ExitCodes.Success, run.Error);
        Assert.Equal("one", File.ReadAllText(_tool.PathOf("out/report.txt")));
        Assert.Equal("two", File.ReadAllText(_tool.PathOf("out/report-2.txt")));
        Assert.Contains("report-2.txt", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void ANumberedNameIsLookedForOnlySoFar()
    {
        EgapSession session = new(new CliConsole(() => Stream.Null, () => Stream.Null, TextWriter.Null, TextWriter.Null), _tool.Folder, _ => null);
        _tool.Write("out/a.txt", "one"u8.ToArray());
        Directory.CreateDirectory(_tool.PathOf("out/a-2.txt"));
        string path = Path.Combine(_tool.PathOf("out"), "a.txt");

        Assert.Throws<InvalidOperationException>(() => OutputOptions.WriteNew(session, path, "new"u8, [], last: 2));
        Assert.Single(Directory.GetFiles(_tool.PathOf("out")));
        Assert.Equal(Path.Combine(_tool.PathOf("out"), "a-3.txt"), OutputOptions.WriteNew(session, path, "new"u8, [], last: 3));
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
