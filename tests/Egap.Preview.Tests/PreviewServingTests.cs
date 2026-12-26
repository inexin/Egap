using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

using Egap.Documents;

namespace Egap.Preview.Tests;

/// <summary>The preview keeps serving and shows the newest version of what it watches.</summary>
public sealed partial class PreviewServingTests
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(20) };

    [Fact]
    public async Task OneConnectionThatFailsToOpenDoesNotStopTheServer()
    {
        int calls = 0;
        using PreviewServer server = new(new PreviewState(), 0, (listener, token) =>
            Interlocked.Increment(ref calls) == 1 ? throw new SocketException((int)SocketError.ConnectionReset) : listener.AcceptTcpClientAsync(token));

        string page = await Client.GetStringAsync(server.Address, TestContext.Current.CancellationToken);

        Assert.Contains("egap-preview", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnUpdateBeforeTheEventStreamOpensReloadsThePage()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        PreviewState state = new();
        using PreviewServer server = new(state, 0);
        state.Set([], "one", null);
        string page = await Client.GetStringAsync(server.Address, token);
        state.Set([], "two", null);

        string events = EventsAddress().Match(page).Groups[1].Value;
        Assert.Equal("data: 2", await FirstData(server.Address + events.TrimStart('/'), token));

        // A page another run of the server drew reloads too, whatever number it shows.
        Assert.Equal("data: 2", await FirstData(server.Address + "events?since=earlier-2", token));
    }

    [Fact]
    public void AnOlderDrawingNeverReplacesANewerOne()
    {
        string folder = Directory.CreateTempSubdirectory("egap-preview-").FullName;
        try
        {
            string file = Path.Combine(folder, "notes.docx");
            File.WriteAllText(file, "first");
            using ManualResetEventSlim drawing = new();
            using ManualResetEventSlim finish = new();
            PreviewState state = new();
            using FilePreview preview = new(state, file, 24, bytes =>
            {
                string text = Encoding.UTF8.GetString(bytes);
                if (text == "slow")
                {
                    drawing.Set();
                    finish.Wait(TimeSpan.FromSeconds(10));
                }

                return Package(text);
            });
            File.WriteAllText(file, "slow");
            Thread slow = new(preview.Render);
            slow.Start();
            Assert.True(drawing.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            File.WriteAllText(file, "new");

            preview.Render();
            finish.Set();

            Assert.True(slow.Join(TimeSpan.FromSeconds(10)));
            Assert.Equal("new", state.Snapshot().Name);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        static byte[] Package(string name)
        {
            using MemoryStream bytes = new();
            using (ZipArchive archive = new(bytes, ZipArchiveMode.Create, leaveOpen: true))
            {
                using Stream entry = archive.CreateEntry("name.txt").Open();
                entry.Write(Encoding.UTF8.GetBytes(name));
            }

            return bytes.ToArray();
        }
    }

    [Fact]
    public void AFileAnEditorHoldsOpenIsShown()
    {
        string folder = Directory.CreateTempSubdirectory("egap-preview-").FullName;
        try
        {
            string file = Path.Combine(folder, "notes.docx");
            Document document = new();
            document.AddSection().Body.AddParagraph("Open in an editor");
            document.Save(file);
            using FileStream editor = new(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            PreviewState state = new();

            using FilePreview preview = new(state, file, 24);

            Assert.Null(state.Snapshot().Error);
            Assert.Single(state.Snapshot().Pages);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("--port", "70000")]
    [InlineData("no-such-folder/letter.docx", "--port", "0")]
    [InlineData("--port", "taken")]
    public async Task AStartThatCannotWorkSaysWhyInOneLine(params string[] arguments)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        TcpListener other = new(IPAddress.Loopback, 0);
        other.Start();
        ProcessStartInfo start = new("dotnet") { RedirectStandardError = true, RedirectStandardOutput = true, WorkingDirectory = Path.GetTempPath() };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Egap.Preview.dll"));
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument == "taken" ? ((IPEndPoint)other.LocalEndpoint).Port.ToString(System.Globalization.CultureInfo.InvariantCulture) : argument);
        }

        start.ArgumentList.Add("--no-open");
        using Process process = Process.Start(start)!;
        try
        {
            Task<string> error = process.StandardError.ReadToEndAsync(token);
            await process.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(30), token);

            string text = (await error).Trim();
            Assert.InRange(process.ExitCode, 1, 2);
            Assert.StartsWith("egap-preview: ", text, StringComparison.Ordinal);
            Assert.DoesNotContain('\n', text);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
            }

            other.Stop();
        }
    }

    private static async Task<string?> FirstData(string address, CancellationToken token)
    {
        using HttpResponseMessage events = await Client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token);
        using StreamReader reader = new(await events.Content.ReadAsStreamAsync(token));
        string? line;
        do
        {
            line = await reader.ReadLineAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(5), token);
        }
        while (line is not null && !line.StartsWith("data:", StringComparison.Ordinal));

        return line;
    }

    [GeneratedRegex(@"new EventSource\('([^']+)'\)")]
    private static partial Regex EventsAddress();
}
