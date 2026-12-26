using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;

using Egap.Documents;
using Egap.Documents.Layout;
using Egap.Preview;

int port = DocumentPreview.DefaultPort;
double dpi = 110;
bool open = true;
string? file = null;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], CultureInfo.InvariantCulture, out int p):
            port = p;
            i++;
            break;
        case "--dpi" when i + 1 < args.Length && double.TryParse(args[i + 1], CultureInfo.InvariantCulture, out double d) && d > 0:
            dpi = d;
            i++;
            break;
        case "--no-open":
            open = false;
            break;
        case "-h" or "--help":
            Console.WriteLine("""
                egap-preview [file] [--port 12501] [--dpi 110] [--no-open]

                Shows Egap documents on a local web page. Without a file, it shows what a program sends with
                Document.ShowPreview(); run the program under dotnet watch and the page follows every edit. With a DOCX
                file, it shows the file and draws it again whenever it changes; HTML and Markdown are shown from code,
                with the add-on that reads them and ShowPreview().
                """);
            return 0;
        default:
            file = args[i];
            break;
    }
}

if (port is < 0 or > 65535)
{
    Console.Error.WriteLine($"egap-preview: --port {port} is not a port; give one from 0 to 65535.");
    return 2;
}

if (file is not null && !Directory.Exists(Path.GetDirectoryName(Path.GetFullPath(file))))
{
    Console.Error.WriteLine($"egap-preview: the folder of '{file}' does not exist.");
    return 2;
}

PreviewState state = new();
PreviewServer started;
try
{
    started = new PreviewServer(state, port);
}
catch (SocketException e)
{
    Console.Error.WriteLine($"egap-preview: port {port} cannot be used ({e.Message}); choose another with --port.");
    return 1;
}

using PreviewServer server = started;
Console.WriteLine($"egap-preview on {server.Address} (Ctrl+C to stop)");
using FilePreview? watcher = file is null ? null : new FilePreview(state, Path.GetFullPath(file), dpi);
if (open)
{
    try
    {
        Process.Start(new ProcessStartInfo(server.Address) { UseShellExecute = true });
    }
    catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
    {
        // No browser to start: the address above is enough.
    }
}

using CancellationTokenSource stop = new();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};
try
{
    await Task.Delay(Timeout.Infinite, stop.Token);
}
catch (OperationCanceledException)
{
}

return 0;

namespace Egap.Preview
{
    /// <summary>A file shown and drawn again whenever it is saved.</summary>
    internal sealed class FilePreview : IDisposable
    {
        private readonly PreviewState state;
        private readonly string path;
        private readonly double dpi;
        private readonly FileSystemWatcher watcher;
        private readonly Timer settle;
        private readonly Func<byte[], byte[]> package;
        private readonly Lock gate = new();
        private bool rendering;
        private bool again;

        /// <summary>Shows a file; <paramref name="package"/> makes the pages from its bytes, when not the usual way.</summary>
        public FilePreview(PreviewState state, string path, double dpi, Func<byte[], byte[]>? package = null)
        {
            this.state = state;
            this.path = path;
            this.dpi = dpi;
            this.package = package ?? Package;
            Render();
            watcher = new FileSystemWatcher(Path.GetDirectoryName(path)!, Path.GetFileName(path)) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName };

            // Editors save in bursts (truncate, write, rename): draw once things settle.
            settle = new Timer(_ => Render(), null, Timeout.Infinite, Timeout.Infinite);
            watcher.Changed += (_, _) => settle.Change(200, Timeout.Infinite);
            watcher.Created += (_, _) => settle.Change(200, Timeout.Infinite);
            watcher.Renamed += (_, _) => settle.Change(200, Timeout.Infinite);
            watcher.EnableRaisingEvents = true;
        }

        /// <summary>
        /// Draws the file, one drawing at a time. A call while one runs leaves it to that one to draw once more, so an
        /// older version is never shown after a newer one.
        /// </summary>
        public void Render()
        {
            lock (gate)
            {
                if (rendering)
                {
                    again = true;
                    return;
                }

                rendering = true;
            }

            bool done = false;
            try
            {
                while (!done)
                {
                    Draw();
                    lock (gate)
                    {
                        done = !again;
                        again = false;
                        rendering = !done;
                    }
                }
            }
            finally
            {
                if (!done)
                {
                    lock (gate)
                    {
                        rendering = false;
                    }
                }
            }
        }

        private void Draw()
        {
            string name = Path.GetFileName(path);
            try
            {
                state.Update(package(ReadShared(path)));
            }
            catch (Exception e) when (e is IOException or DocumentException or NotSupportedException or UnauthorizedAccessException or InvalidDataException or FormatException)
            {
                state.Set([], name, e.Message);
            }
        }

        /// <summary>
        /// The file's bytes, read beside an editor that keeps it open for writing (Word does), retried for a moment while
        /// one locks it whole or swaps it.
        /// </summary>
        private static byte[] ReadShared(string path)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using MemoryStream bytes = new();
                    file.CopyTo(bytes);
                    return bytes.ToArray();
                }
                catch (IOException) when (attempt < 5 && File.Exists(path))
                {
                    Thread.Sleep(100);
                }
            }
        }

        private byte[] Package(byte[] bytes)
        {
            Document document = Document.Load(bytes, Path.GetExtension(path), out _, null, Path.GetDirectoryName(path));
            document.FileName = path;
            return DocumentPreview.Package(document, new LayoutOptions(), dpi, Path.GetFileName(path));
        }

        public void Dispose()
        {
            watcher.Dispose();
            settle.Dispose();
        }
    }
}
