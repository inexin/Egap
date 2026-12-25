namespace Egap.Cli.Tests;

/// <summary>A typed <c>@name</c> is a response file, unless it names a file as written or the output of a command.</summary>
public sealed class ResponseFileTests : IDisposable
{
    private readonly Tool _tool = new();

    public ResponseFileTests() => _tool.Copy("encrypted/plain.pdf", "a.pdf");

    public void Dispose() => _tool.Dispose();

    [Fact]
    public void AResponseFileStillGivesArguments()
    {
        File.WriteAllLines(_tool.PathOf("args.rsp"), ["a.pdf", "-o", "from-file.pdf", "--text", "from-the-file"]);

        Ok("stamp", "@args.rsp");

        Assert.Contains("from-the-file", Ok("text", "from-file.pdf"), StringComparison.Ordinal);
    }

    [Fact]
    public void AResponseFileStillGivesAStepsOptions()
    {
        File.WriteAllLines(_tool.PathOf("args.rsp"), ["--text", "from-the-file"]);

        Ok("run", "a.pdf", "stamp", "@args.rsp", "+", "save", "o.pdf");

        Assert.Contains("from-the-file", Ok("text", "o.pdf"), StringComparison.Ordinal);
    }

    [Fact]
    public void AFileWhoseNameStartsWithAtIsTakenAsWritten()
    {
        _tool.Copy("encrypted/plain.pdf", "@2x.pdf");
        File.WriteAllText(_tool.PathOf("2x.pdf"), "--help");

        Assert.DoesNotContain("Usage:", Ok("info", "@2x.pdf"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("-o")]
    [InlineData("--output")]
    public void ANewOutputMayStartWithAt(string option)
    {
        Ok("stamp", "a.pdf", "--text", "x", option, "@new.pdf");

        Assert.True(File.Exists(_tool.PathOf("@new.pdf")));
    }

    [Fact]
    public void ASaveStepsPathMayStartWithAt()
    {
        Ok("run", "a.pdf", "stamp", "--text", "x", "+", "save", "@new.pdf");

        Assert.True(File.Exists(_tool.PathOf("@new.pdf")));
    }

    [Fact]
    public void AWorkflowFileReadsNoResponseFiles()
    {
        File.WriteAllText(_tool.PathOf("lines.txt"), "line-from-the-file");
        File.WriteAllText(_tool.PathOf("w.json"), """{ "egap": 1, "steps": [ { "op": "stamp", "text": "@lines.txt" }, { "op": "save", "path": "o.pdf" } ] }""");

        Ok("run", "a.pdf", "--workflow", "w.json", "--save-workflow", "again.json");

        Assert.Contains("@lines.txt", Ok("text", "o.pdf"), StringComparison.Ordinal);
        Assert.DoesNotContain("line-from-the-file", File.ReadAllText(_tool.PathOf("again.json")), StringComparison.Ordinal);
    }

    private string Ok(params string[] args)
    {
        ToolRun run = _tool.Run(args);
        Assert.True(run.Code == 0, run.Error);
        return run.Text;
    }
}
