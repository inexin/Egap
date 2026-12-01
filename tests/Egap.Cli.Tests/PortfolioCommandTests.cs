using Egap.Pdf;

namespace Egap.Cli.Tests;

public sealed class PortfolioCommandTests : IDisposable
{
    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    private void MakeCover(string name)
    {
        using PdfDocument document = PdfDocument.Create();
        document.Pages.AddBlank();
        document.Save(_tool.PathOf(name));
    }

    [Fact]
    public void CreateListAndExtractKeepFoldersAndBytes()
    {
        MakeCover("cover.pdf");
        _tool.Write("a.txt", "alpha"u8.ToArray());
        _tool.Write("b.csv", "1,2\n"u8.ToArray());
        ToolRun create = _tool.Run("portfolio", "create", "cover.pdf", "--file", "a.txt", "--file", "Data/2026=b.csv", "--view", "tile",
            "--field", "name:Name:filename", "--field", "size:Size:size", "--sort", "size:desc", "--initial", "a.txt", "-o", "portfolio.pdf");
        Assert.Equal(ExitCodes.Success, create.Code);

        using (PdfDocument pdf = PdfDocument.Open(_tool.PathOf("portfolio.pdf")))
        {
            Assert.Equal(PdfPortfolioView.Tile, pdf.Portfolio.View);
            Assert.Equal(["name", "size"], pdf.Portfolio.Fields.Select(f => f.Key));
            Assert.Equal([new PdfPortfolioSortKey("size", false)], pdf.Portfolio.Sort);
            Assert.Equal("a.txt", pdf.Portfolio.InitialFile);
            Assert.Equal(["Data", "Data/2026"], pdf.Portfolio.AllFolders().Skip(1).Select(f => f.Path));
        }

        ToolRun list = _tool.Run("portfolio", "list", "portfolio.pdf");
        Assert.Equal(ExitCodes.Success, list.Code);
        Assert.Contains("portfolio, tile view, 2 files", list.Text, StringComparison.Ordinal);
        Assert.Contains("Data/2026/b.csv (4 bytes)", list.Text, StringComparison.Ordinal);
        Assert.Contains("sort: size descending", list.Text, StringComparison.Ordinal);

        Assert.Equal(ExitCodes.Success, _tool.Run("portfolio", "extract", "portfolio.pdf", "-o", "out/").Code);
        Assert.Equal("alpha"u8.ToArray(), File.ReadAllBytes(_tool.PathOf(Path.Combine("out", "a.txt"))));
        Assert.Equal("1,2\n"u8.ToArray(), File.ReadAllBytes(_tool.PathOf(Path.Combine("out", "Data", "2026", "b.csv"))));
    }

    [Fact]
    public void BadOptionsAreUsageErrors()
    {
        MakeCover("cover.pdf");
        Assert.Equal(ExitCodes.Usage, _tool.Run("portfolio", "create", "cover.pdf", "--view", "custom", "-o", "x.pdf").Code);
        Assert.Equal(ExitCodes.Usage, _tool.Run("portfolio", "create", "cover.pdf", "--field", "k:K:colour", "-o", "x.pdf").Code);
        ToolRun plain = _tool.Run("portfolio", "list", "cover.pdf");
        Assert.Contains("not a portfolio", plain.Text, StringComparison.Ordinal);
    }
}
