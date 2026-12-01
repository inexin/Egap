using System.Text;

using Egap.Pdf;

namespace Egap.Cli.Tests;

public sealed class CommentCommandTests : IDisposable
{
    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    private void MakeCommented(string name)
    {
        using PdfDocument document = PdfDocument.Create();
        document.Pages.AddBlank();
        document.Pages.AddBlank();
        PdfTextAnnotation note = document.Pages[0].Annotations.Add(new PdfTextAnnotation(new PdfRectangle(10, 10, 30, 30), "First"));
        note.Name = "n1";
        document.Pages[1].Annotations.Add(new PdfSquareAnnotation(new PdfRectangle(50, 50, 150, 100)) { Contents = "Second" });
        document.Save(_tool.PathOf(name));
    }

    private void MakeBlank(string name, int pages)
    {
        using PdfDocument document = PdfDocument.Create();
        for (int i = 0; i < pages; i++)
        {
            document.Pages.AddBlank();
        }

        document.Save(_tool.PathOf(name));
    }

    [Theory]
    [InlineData("xfdf")]
    [InlineData("fdf")]
    public void ExportAndImportComments(string extension)
    {
        MakeCommented("reviewed.pdf");
        MakeBlank("clean.pdf", 2);
        Assert.Equal(ExitCodes.Success, _tool.Run("comments", "export", "reviewed.pdf", "-o", $"notes.{extension}").Code);
        ToolRun import = _tool.Run("comments", "import", "clean.pdf", "--data", $"notes.{extension}", "-o", "merged.pdf", "--verbose");
        Assert.Equal(ExitCodes.Success, import.Code);
        Assert.Contains("added 2 comments", import.Error, StringComparison.Ordinal);

        using (PdfDocument merged = PdfDocument.Open(_tool.PathOf("merged.pdf")))
        {
            Assert.Equal("First", merged.Pages[0].Annotations.Single().Contents);
            Assert.Equal("Second", merged.Pages[1].Annotations.Single().Contents);
        }

        ToolRun again = _tool.Run("comments", "import", "merged.pdf", "--data", $"notes.{extension}", "-o", "twice.pdf", "--verbose");
        Assert.Contains("added 1 comment, 1 already there", again.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportsChosenPagesToStandardOutput()
    {
        MakeCommented("reviewed.pdf");
        ToolRun run = _tool.Run("comments", "export", "reviewed.pdf", "--pages", "2");
        Assert.Equal(ExitCodes.Success, run.Code);
        string xfdf = Encoding.UTF8.GetString(run.Bytes);
        Assert.Contains("<square page=\"1\"", xfdf, StringComparison.Ordinal);
        Assert.DoesNotContain("<text", xfdf, StringComparison.Ordinal);
    }

    [Fact]
    public void WrongFormatsAndMissingPagesAreReported()
    {
        MakeCommented("reviewed.pdf");
        MakeBlank("one.pdf", 1);
        Assert.Equal(ExitCodes.Usage, _tool.Run("comments", "export", "reviewed.pdf", "-f", "xml").Code);
        _tool.Write("values.xml", "<?xml version=\"1.0\"?><fields><a>1</a></fields>"u8.ToArray());
        Assert.Equal(ExitCodes.Usage, _tool.Run("comments", "import", "one.pdf", "--data", "values.xml", "-o", "x.pdf").Code);

        Assert.Equal(ExitCodes.Success, _tool.Run("comments", "export", "reviewed.pdf", "-o", "notes.xfdf").Code);
        ToolRun import = _tool.Run("comments", "import", "one.pdf", "--data", "notes.xfdf", "-o", "out.pdf");
        Assert.Contains("1 comment is for pages the file does not have", import.Error, StringComparison.Ordinal);
    }
}
