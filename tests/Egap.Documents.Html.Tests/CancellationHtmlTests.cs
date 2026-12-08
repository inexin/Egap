using System.Collections.Concurrent;
using System.Text;

using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Html.Tests;

/// <summary>Cancellation, the asynchronous loads and their resolver, and style sheets' @import rules.</summary>
public sealed class CancellationHtmlTests
{
    private static readonly byte[] Png = Convert.FromBase64String(MhtmlTests.Png);

    private static readonly Uri Site = new("https://example.com/site/");

    private static CancellationToken Cancelled => new(canceled: true);

    private static string Paragraphs(int count, string? at50 = null) =>
        "<html><body>" + string.Concat(Enumerable.Range(0, count).Select(i => i == 50 && at50 is not null ? at50 : $"<p>Paragraph {i}</p>")) + "</body></html>";

    /// <summary>An asynchronous resolver over a set of files, counting what it is asked for and how many fetches run at once.</summary>
    private sealed class Server(Dictionary<string, byte[]> files, int delay = 0)
    {
        private int running;

        public ConcurrentQueue<Uri> Asked { get; } = new();

        public int MostAtOnce { get; private set; }

        public async ValueTask<byte[]?> Fetch(Uri uri, CancellationToken cancellationToken)
        {
            Asked.Enqueue(uri);
            int now = Interlocked.Increment(ref running);
            lock (this)
            {
                MostAtOnce = Math.Max(MostAtOnce, now);
            }

            try
            {
                await Task.Delay(delay, cancellationToken);
                return files.TryGetValue(uri.AbsolutePath, out byte[]? bytes) ? bytes : null;
            }
            finally
            {
                Interlocked.Decrement(ref running);
            }
        }
    }

    [Fact]
    public void PreCancelledParseAndLoadThrowBeforeReading()
    {
        bool asked = false;
        HtmlLoadOptions options = new()
        {
            BaseUri = Site,
            ResourceResolver = _ =>
        {
            asked = true;
            return null;
        },
        };
        string missing = Path.Combine(Path.GetTempPath(), "egap-missing-" + Guid.NewGuid() + ".html");

        Assert.Throws<OperationCanceledException>(() => HtmlFormat.Parse("<p><img src=a.png></p>", options, Cancelled));
        Assert.Throws<OperationCanceledException>(() => HtmlFormat.Load(missing, options, Cancelled));
        Assert.Throws<OperationCanceledException>(() => HtmlFormat.Load(new MemoryStream([60]), options, Cancelled));
        Assert.Throws<OperationCanceledException>(() => EpubFormat.Load(missing, null, Cancelled));
        Assert.False(asked);
    }

    [Fact]
    public async Task PreCancelledAsyncLoadsThrowBeforeFetching()
    {
        Server server = new([]);
        HtmlLoadOptions options = new() { BaseUri = Site, ResourceResolverAsync = server.Fetch };
        string missing = Path.Combine(Path.GetTempPath(), "egap-missing-" + Guid.NewGuid() + ".html");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => HtmlFormat.ParseAsync("<p><img src=a.png></p>", options, Cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => HtmlFormat.LoadAsync(missing, options, Cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => EpubFormat.LoadAsync(missing, null, Cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PdfConvert.FromHtmlAsync("<p>x</p>", null, options, Cancelled));
        Assert.Empty(server.Asked);
    }

    [Fact]
    public void CancellingFromTheResolverStopsTheRead()
    {
        using CancellationTokenSource source = new();
        HtmlLoadOptions options = new()
        {
            BaseUri = Site,
            ResourceResolver = _ =>
            {
                source.Cancel();
                return null;
            },
        };

        Assert.Throws<OperationCanceledException>(() => HtmlFormat.Parse(Paragraphs(200, "<p><img src=stop.png></p>"), options, source.Token));
    }

    [Fact]
    public async Task CancellingDuringFetchesStopsTheAsyncRead()
    {
        using CancellationTokenSource source = new();
        HtmlLoadOptions options = new()
        {
            BaseUri = Site,
            ResourceResolverAsync = async (_, token) =>
            {
                await source.CancelAsync();
                await Task.Delay(Timeout.Infinite, token);
                return null;
            },
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => HtmlFormat.ParseAsync(Paragraphs(60, "<p><img src=stop.png></p>"), options, source.Token));
    }

    [Fact]
    public void TheDefaultTokenReadsAsBefore()
    {
        string html = Paragraphs(60);

        Assert.Equal(HtmlFormat.Parse(html).GetText(), HtmlFormat.Parse(html, null, CancellationToken.None).GetText());
        using CancellationTokenSource source = new();
        Assert.Equal(HtmlFormat.Parse(html).GetText(), HtmlFormat.Parse(html, null, source.Token).GetText());
    }

    [Fact]
    public void ImportsAreFollowedWithTheSynchronousResolver()
    {
        Dictionary<string, byte[]> files = new()
        {
            ["/site/a.css"] = Encoding.UTF8.GetBytes("@import url(\"css/b.css\"); p { font-size: 20pt; }"),
            ["/site/css/b.css"] = Encoding.UTF8.GetBytes("@import \"c.css\"; p { font-style: italic; }"),
            ["/site/css/c.css"] = Encoding.UTF8.GetBytes("p { color: #ff0000; font-size: 8pt; }"),
        };

        Document document = HtmlFormat.Parse("<link rel=stylesheet href=a.css><p>Text</p>", new HtmlLoadOptions
        {
            BaseUri = Site,
            ResourceResolver = uri => files.GetValueOrDefault(uri.AbsolutePath),
        });

        RunFormat format = document.Descendants<Run>().First().Format;
        Assert.Equal(DocumentColor.FromHex("FF0000"), format.Color);
        Assert.True(format.Italic);

        // The importing sheet's own rules come after the imported ones, so they win.
        Assert.Equal(20, format.Size);
    }

    [Fact]
    public async Task AsyncLoadFetchesImportChainsAndPictures()
    {
        Dictionary<string, byte[]> files = new()
        {
            ["/site/a.css"] = Encoding.UTF8.GetBytes("@import url(\"css/b.css\"); h1 { font-size: 30pt; }"),
            ["/site/css/b.css"] = Encoding.UTF8.GetBytes("@import \"c.css\"; p { font-style: italic; }"),
            ["/site/css/c.css"] = Encoding.UTF8.GetBytes("p { color: #ff0000; }"),
            ["/site/one.png"] = Png,
            ["/site/img/two.png"] = Png,
        };
        Server server = new(files, delay: 5);

        Document document = await HtmlFormat.ParseAsync(
            "<link rel=stylesheet href=a.css><h1>Title</h1><p>Text <img src=one.png> <img src=img/two.png></p>",
            new HtmlLoadOptions { BaseUri = Site, ResourceResolverAsync = server.Fetch },
            TestContext.Current.CancellationToken);

        Run text = document.Descendants<Run>().First(r => r.Text.Contains("Text", StringComparison.Ordinal));
        Assert.Equal(DocumentColor.FromHex("FF0000"), text.Format.Color);
        Assert.True(text.Format.Italic);
        Assert.Equal(2, document.Descendants<Picture>().Count());
        Assert.All(document.Descendants<Picture>(), p => Assert.Equal(Png, p.Image.Bytes.ToArray()));

        // Each address is fetched once.
        Assert.Equal(files.Count, server.Asked.Count);
        Assert.Equal(files.Keys.Order(), server.Asked.Select(u => u.AbsolutePath).Order());
    }

    [Fact]
    public async Task AsyncLoadStopsAfterThreeRoundsOfFetching()
    {
        // An inline sheet imports a, which imports b, which imports c, which imports d: three rounds fetch a, b and c.
        Dictionary<string, byte[]> files = new()
        {
            ["/site/a.css"] = Encoding.UTF8.GetBytes("@import \"b.css\";"),
            ["/site/b.css"] = Encoding.UTF8.GetBytes("@import \"c.css\";"),
            ["/site/c.css"] = Encoding.UTF8.GetBytes("@import \"d.css\"; p { color: #00ff00; }"),
            ["/site/d.css"] = Encoding.UTF8.GetBytes("p { font-style: italic; }"),
        };
        Server server = new(files);

        Document document = await HtmlFormat.ParseAsync(
            "<style>@import \"a.css\";</style><p>Text</p>",
            new HtmlLoadOptions { BaseUri = Site, ResourceResolverAsync = server.Fetch },
            TestContext.Current.CancellationToken);

        Assert.Equal(["/site/a.css", "/site/b.css", "/site/c.css"], server.Asked.Select(u => u.AbsolutePath).Order());
        RunFormat format = document.Descendants<Run>().First().Format;
        Assert.Equal(DocumentColor.FromHex("00FF00"), format.Color);
        Assert.False(format.Italic);

        // The synchronous resolver follows the whole chain.
        Document whole = HtmlFormat.Parse("<style>@import \"a.css\";</style><p>Text</p>", new HtmlLoadOptions
        {
            BaseUri = Site,
            ResourceResolver = uri => files.GetValueOrDefault(uri.AbsolutePath),
        });
        Assert.True(whole.Descendants<Run>().First().Format.Italic);
    }

    [Fact]
    public async Task AsyncFetchesRunSeveralAtOnceUpToTheCap()
    {
        Dictionary<string, byte[]> files = [];
        StringBuilder html = new("<p>");
        for (int i = 0; i < 24; i++)
        {
            files[$"/site/{i}.png"] = Png;
            html.Append(System.Globalization.CultureInfo.InvariantCulture, $"<img src={i}.png>");
        }

        Server server = new(files, delay: 30);

        Document document = await HtmlFormat.ParseAsync(html.ToString(), new HtmlLoadOptions { BaseUri = Site, ResourceResolverAsync = server.Fetch }, TestContext.Current.CancellationToken);

        Assert.Equal(24, document.Descendants<Picture>().Count());
        Assert.Equal(24, server.Asked.Count);
        Assert.InRange(server.MostAtOnce, 2, ResourceRounds.MaxParallelFetches);
    }

    [Fact]
    public async Task AsyncLoadPrefersTheAsyncResolverAndFallsBackToTheSyncOne()
    {
        Server server = new(new Dictionary<string, byte[]> { ["/site/a.png"] = Png });
        bool syncAsked = false;
        HtmlLoadOptions both = new()
        {
            BaseUri = Site,
            ResourceResolver = _ =>
            {
                syncAsked = true;
                return null;
            },
            ResourceResolverAsync = server.Fetch,
        };

        Document fromAsync = await HtmlFormat.ParseAsync("<p><img src=a.png></p>", both, TestContext.Current.CancellationToken);
        Assert.Single(fromAsync.Descendants<Picture>());
        Assert.False(syncAsked);

        // The synchronous methods use the synchronous resolver when both are set.
        Assert.Empty(HtmlFormat.Parse("<p><img src=a.png></p>", both).Descendants<Picture>());
        Assert.True(syncAsked);

        // With only a synchronous resolver, the asynchronous methods call it.
        Document fromSync = await HtmlFormat.ParseAsync("<p><img src=a.png></p>", new HtmlLoadOptions { BaseUri = Site, ResourceResolver = _ => Png }, TestContext.Current.CancellationToken);
        Assert.Single(fromSync.Descendants<Picture>());
    }

    [Fact]
    public void SynchronousLoadsRefuseOptionsWithOnlyAnAsyncResolver()
    {
        HtmlLoadOptions html = new() { ResourceResolverAsync = (_, _) => ValueTask.FromResult<byte[]?>(null) };

        Assert.Contains("HtmlFormat.ParseAsync", Assert.Throws<ArgumentException>(() => HtmlFormat.Parse("<p>x</p>", html)).Message, StringComparison.Ordinal);
        Assert.Contains("HtmlFormat.LoadAsync", Assert.Throws<ArgumentException>(() => HtmlFormat.Load(new MemoryStream("<p>x</p>"u8.ToArray()), html)).Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => HtmlFormat.LoadMhtml(new MemoryStream([1]), html));

        byte[] book = Sample().ToEpub();
        EpubLoadOptions epub = new() { ResourceResolverAsync = (_, _) => ValueTask.FromResult<byte[]?>(null) };
        Assert.Contains("EpubFormat.LoadAsync", Assert.Throws<ArgumentException>(() => EpubFormat.Load(new MemoryStream(book), epub)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EpubLoadsWithATokenAndAsynchronously()
    {
        byte[] book = Sample().ToEpub();
        string text = EpubFormat.Load(new MemoryStream(book)).GetText();
        using CancellationTokenSource source = new();

        Assert.Equal(text, EpubFormat.Load(new MemoryStream(book), null, source.Token).GetText());
        Assert.Equal(text, (await EpubFormat.LoadAsync(new MemoryStream(book), null, TestContext.Current.CancellationToken)).GetText());
        Assert.Equal(text, (await EpubFormat.LoadAsync(new MemoryStream(book), new EpubLoadOptions
        {
            ResourceResolverAsync = (_, _) => ValueTask.FromResult<byte[]?>(null),
        }, TestContext.Current.CancellationToken)).GetText());
    }

    [Fact]
    public async Task HtmlLoadsAsynchronouslyFromFilesAndStreams()
    {
        string path = Path.Combine(Path.GetTempPath(), "egap-async-" + Guid.NewGuid() + ".html");
        File.WriteAllText(path, Paragraphs(10));
        try
        {
            Document fromFile = await HtmlFormat.LoadAsync(path, cancellationToken: TestContext.Current.CancellationToken);
            Document fromStream = await HtmlFormat.LoadAsync(new MemoryStream(File.ReadAllBytes(path)), cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(HtmlFormat.Load(path).GetText(), fromFile.GetText());
            Assert.Equal(fromFile.GetText(), fromStream.GetText());
            Assert.Equal(path, fromFile.FileName);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task FromHtmlAsyncConvertsWithTheAsyncResolver()
    {
        Server server = new(new Dictionary<string, byte[]>
        {
            ["/site/style.css"] = Encoding.UTF8.GetBytes("p { color: #0000ff; }"),
            ["/site/a.png"] = Png,
        });

        using PdfDocument pdf = await PdfConvert.FromHtmlAsync(
            "<link rel=stylesheet href=style.css>" + Paragraphs(80, "<p><img src=a.png width=40></p>"),
            new PdfConvertOptions { PageSize = PdfPageSize.A4 },
            new HtmlLoadOptions { BaseUri = Site, ResourceResolverAsync = server.Fetch },
            TestContext.Current.CancellationToken);

        Assert.True(pdf.Pages.Count >= 2);
        Assert.Equal(2, server.Asked.Count);

        using PdfDocument plain = await PdfConvert.FromHtmlAsync("<p>Plain</p>", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Single(plain.Pages);
    }

    [Fact]
    public void DocumentLoadPassesTheTokenToHtml()
    {
        HtmlFormat.Register();
        string path = Path.Combine(Path.GetTempPath(), "egap-token-" + Guid.NewGuid() + ".html");
        File.WriteAllText(path, Paragraphs(10));
        try
        {
            using CancellationTokenSource source = new();
            Assert.Equal(HtmlFormat.Load(path).GetText(), Document.Load(path, null, source.Token).GetText());
            Assert.Throws<OperationCanceledException>(() => Document.Load(path, null, Cancelled));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static Document Sample()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        body.AddParagraph("Chapter one");
        body.AddParagraph("Some text in it.");
        return document;
    }
}
