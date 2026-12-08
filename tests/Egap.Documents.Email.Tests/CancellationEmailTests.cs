using System.Text;

namespace Egap.Documents.Email.Tests;

/// <summary>Cancellation and the asynchronous load with its resolver.</summary>
public sealed class CancellationEmailTests
{
    // A 1x1 PNG.
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==");

    private const string Remote = "From: a@example.com\nTo: b@example.com\nSubject: r\nContent-Type: text/html\n\n<p>Hello</p><img src=\"https://example.com/a.png\">\n";

    private static byte[] Eml(string text) => Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\r\n"));

    [Fact]
    public async Task PreCancelledLoadsThrowBeforeReading()
    {
        CancellationToken cancelled = new(canceled: true);
        string missing = Path.Combine(Path.GetTempPath(), "egap-missing-" + Guid.NewGuid() + ".eml");

        Assert.Throws<OperationCanceledException>(() => EmailFormat.Load(missing, null, cancelled));
        Assert.Throws<OperationCanceledException>(() => EmailFormat.Load(new MemoryStream(Eml(Remote)), null, cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => EmailFormat.LoadAsync(missing, null, cancelled));
    }

    [Fact]
    public void CancellingFromTheResolverStopsTheRead()
    {
        using CancellationTokenSource source = new();
        EmailLoadOptions options = new()
        {
            ResourceResolver = _ =>
            {
                source.Cancel();
                return null;
            },
        };

        Assert.Throws<OperationCanceledException>(() => EmailFormat.Load(new MemoryStream(Eml(Remote + string.Concat(Enumerable.Repeat("<p>More</p>", 50)))), options, source.Token));
    }

    [Fact]
    public async Task AsyncLoadFetchesThroughTheAsyncResolver()
    {
        List<Uri> asked = [];
        EmailLoadOptions options = new()
        {
            ResourceResolverAsync = async (uri, token) =>
            {
                await Task.Yield();
                lock (asked)
                {
                    asked.Add(uri);
                }

                return Png;
            },
        };

        Document document = await EmailFormat.LoadAsync(new MemoryStream(Eml(Remote)), options, TestContext.Current.CancellationToken);

        Assert.Equal([new Uri("https://example.com/a.png")], asked);
        Assert.Equal(Png, Assert.Single(document.Descendants<Picture>()).Image.Bytes.ToArray());
        Assert.Contains("Hello", document.GetText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoadsWithATokenReadAsBefore()
    {
        string path = Path.Combine(Path.GetTempPath(), "egap-mail-" + Guid.NewGuid() + ".eml");
        File.WriteAllBytes(path, Eml(Remote));
        try
        {
            using CancellationTokenSource source = new();
            string text = EmailFormat.Load(path).GetText();
            Assert.Equal(text, EmailFormat.Load(path, null, source.Token).GetText());
            Assert.Equal(text, (await EmailFormat.LoadAsync(path, null, TestContext.Current.CancellationToken)).GetText());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SynchronousLoadsRefuseOptionsWithOnlyAnAsyncResolver()
    {
        EmailLoadOptions options = new() { ResourceResolverAsync = (_, _) => ValueTask.FromResult<byte[]?>(null) };

        ArgumentException refused = Assert.Throws<ArgumentException>(() => EmailFormat.Load(new MemoryStream(Eml(Remote)), options));
        Assert.Contains("EmailFormat.LoadAsync", refused.Message, StringComparison.Ordinal);
    }
}
