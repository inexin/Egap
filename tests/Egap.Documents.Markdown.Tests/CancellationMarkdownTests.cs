namespace Egap.Documents.Markdown.Tests;

/// <summary>Cancellation tokens on reading Markdown.</summary>
public sealed class CancellationMarkdownTests
{
    private static string Text(int paragraphs) => string.Join("\n\n", Enumerable.Range(0, paragraphs).Select(i => $"Paragraph **{i}**"));

    [Fact]
    public void PreCancelledReadsThrowBeforeReading()
    {
        CancellationToken cancelled = new(canceled: true);
        string missing = Path.Combine(Path.GetTempPath(), "egap-missing-" + Guid.NewGuid() + ".md");

        Assert.Throws<OperationCanceledException>(() => MarkdownFormat.Parse(Text(3), null, cancelled));
        Assert.Throws<OperationCanceledException>(() => MarkdownFormat.Load(missing, null, cancelled));
        Assert.Throws<OperationCanceledException>(() => MarkdownFormat.Load(new MemoryStream("# x"u8.ToArray()), null, cancelled));
    }

    [Fact]
    public void CancellingFromTheImageResolverStopsTheRead()
    {
        using CancellationTokenSource source = new();
        MarkdownLoadOptions options = new()
        {
            ImageResolver = _ =>
            {
                source.Cancel();
                return null;
            },
        };

        Assert.Throws<OperationCanceledException>(() => MarkdownFormat.Parse("![a](a.png)\n\n" + Text(50), options, source.Token));
    }

    [Fact]
    public void TheTokenChangesNothingElse()
    {
        using CancellationTokenSource source = new();
        string text = Text(40);

        Assert.Equal(MarkdownFormat.Parse(text).GetText(), MarkdownFormat.Parse(text, null, source.Token).GetText());
        MarkdownFormat.Register();
        string path = Path.Combine(Path.GetTempPath(), "egap-md-" + Guid.NewGuid() + ".md");
        File.WriteAllText(path, text);
        try
        {
            Assert.Equal(MarkdownFormat.Load(path).GetText(), Document.Load(path, null, source.Token).GetText());
            Assert.Throws<OperationCanceledException>(() => Document.Load(path, null, new CancellationToken(canceled: true)));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
