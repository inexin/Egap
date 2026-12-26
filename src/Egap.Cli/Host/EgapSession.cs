using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml;

using Egami;

using Egap.Documents;
using Egap.Documents.Layout;
using Egap.Pdf;

namespace Egap.Cli.Host;

/// <summary>
/// One run of egap: the shared host's session (console, folders, verbosity, batches) plus the read options every command opens
/// PDFs with: safety limits from <c>EGAP_LIMITS</c> and <c>--limit</c>, and <c>--strict</c> (CLI design Q12).
/// </summary>
internal sealed class EgapSession : CliHostSession
{
    /// <summary>What a command takes from a folder unless it says otherwise: most read PDFs alone.</summary>
    public static readonly string[] PdfFiles = ["pdf"];

    /// <summary>The workbooks egap calculates.</summary>
    public static readonly string[] Workbooks = ["xlsx", "xlsm", "xltx", "xltm"];

    /// <summary>The files whose cells egap reads.</summary>
    public static readonly string[] Sheets = [.. Workbooks, "csv", "tsv", "tab"];

    /// <summary>The presentations egap reads.</summary>
    public static readonly string[] Decks = ["pptx", "pptm", "ppsx", "ppsm", "potx", "potm", "ppt", "pps", "pot", "odp", "otp", "fodp"];

    /// <summary>The e-mail messages egap reads.</summary>
    public static readonly string[] Messages = ["eml", "emlx", "msg"];

    /// <summary>What <c>convert</c> reads.</summary>
    public static readonly string[] Convertible =
    [
        .. PdfFiles, .. Sheets, .. Decks, .. Messages, "html", "htm", "xhtml", "mht", "mhtml", "epub", "md", "markdown", "mdown", "mkd", "txt", "text",
        "docx", "dotx", "docm", "dotm", "doc", "dot", "mcw", "rtf", "odt", "ott", "fodt", "fott", "fo", "xslfo", "fob", "xml",
        "png", "jpg", "jpeg", "gif", "bmp", "tif", "tiff", "webp", "djvu", "djv", "ps", "eps", "epsf", "epsi", "xps", "oxps",
    ];

    /// <summary>The full paths of every input named so far, which no output may replace.</summary>
    private readonly ConcurrentDictionary<string, string> _inputs = new(OutputOptions.PathComparer);

    public EgapSession(CliConsole console, string workingDirectory, Func<string, string?> environment)
        : base("egap", console, workingDirectory, environment)
    {
    }

    /// <summary>Gets the options PDFs are opened with, without a password.</summary>
    public PdfReadOptions ReadOptions { get; private set; } = PdfReadOptions.Default;

    /// <summary>Gets the options PostScript programs are run with: the limits on their work and memory.</summary>
    public PdfPostScriptOptions PostScript { get; private set; } = PdfPostScriptOptions.Default;

    /// <summary>Gets or sets the shared options of the command tree.</summary>
    public GlobalOptions? Globals { get; set; }

    /// <summary>Gets or sets the steps of a <c>run</c> given as values rather than words (<c>egap mcp</c>'s run tool).</summary>
    public object? Run { get; set; }

    /// <summary>Gets or sets the extensions a command takes from a folder; null for <see cref="PdfFiles"/>.</summary>
    public IReadOnlyCollection<string>? Takes { get; set; }

    /// <summary>Gets or sets how long one resource may take to fetch over the network, its body included.</summary>
    public TimeSpan FetchTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Gets or sets how long one <c>--regex</c> search may run.</summary>
    public TimeSpan RegexTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <inheritdoc/>
    public override string PatternExample => "*.pdf";

    /// <summary>Remembers files as inputs of this run, so that no output replaces one.</summary>
    public void Claim(IEnumerable<InputFile> inputs)
    {
        foreach (InputFile input in inputs)
        {
            if (input.Path is { } path)
            {
                _inputs.TryAdd(Path.GetFullPath(path), input.Display);
            }
        }
    }

    /// <summary>Remembers one more file the run reads, such as a template, so that no output replaces it.</summary>
    public void Claim(string path, string display) => _inputs.TryAdd(Path.GetFullPath(path), display);

    /// <summary>The input a full path names, as it was given; null when it names none.</summary>
    public string? InputAt(string path) => path != "-" && _inputs.TryGetValue(Path.GetFullPath(path), out string? display) ? display : null;

    /// <summary>Sets the verbosity, the limits (from <c>EGAP_LIMITS</c> and then <c>--limit</c>) and strict reading.</summary>
    public void Configure(Verbosity verbosity, string? limits, bool strict)
    {
        Verbosity = verbosity;
        PdfPostScriptOptions postScript = PdfPostScriptOptions.Default;
        PdfReadOptions options = LimitSpec.Apply(PdfReadOptions.Default, ref postScript, Environment("EGAP_LIMITS"), "EGAP_LIMITS");
        ReadOptions = LimitSpec.Apply(options, ref postScript, limits, "--limit") with { Strict = strict };
        PostScript = postScript;
    }

    /// <inheritdoc/>
    public override bool IsInput(string path)
    {
        string extension = Path.GetExtension(path).TrimStart('.');
        return (Takes ?? PdfFiles).Contains(extension, StringComparer.OrdinalIgnoreCase);
    }

    /// <inheritdoc/>
    public override int? Failure(Exception error) => FailureOf(error);

    /// <inheritdoc/>
    public override string Message(Exception error)
    {
        return error switch
        {
            PdfLimitException or DocumentLimitException => $"exceeds a safety limit: {error.Message} Raise it with --limit if you trust the file.",
            LimitExceededException => $"exceeds a safety limit: {error.Message}",
            PdfPasswordException or DocumentPasswordException => $"{error.Message} Give the password with --password-env, --password-file or --password.",
            HttpRequestException => $"a network request failed: {error.Message}",
            TaskCanceledException => $"a network request timed out: {error.Message}",
            _ => error.Message,
        };
    }

    /// <summary>The exit code an exception from one file maps to, or <see langword="null"/> for a bug, which is not caught.</summary>
    public static int? FailureOf(Exception error)
    {
        return error switch
        {
            PdfLimitException or DocumentLimitException or LimitExceededException => ExitCodes.Limit,
            PdfException or DocumentException or LayoutException or IOException or UnauthorizedAccessException
                or NotSupportedException or InvalidOperationException or ArgumentException or FormatException
                or EgamiException or InvalidDataException or XmlException or JsonException
                or CryptographicException or HttpRequestException => ExitCodes.Failed,

            // A request that ran out of time, which the HTTP client reports as a cancellation.
            TaskCanceledException { InnerException: TimeoutException } => ExitCodes.Failed,
            _ => null,
        };
    }

    /// <summary>Writes the warnings a document collected while it was read and repaired, unless quiet.</summary>
    public void Report(string input, IEnumerable<PdfWarning> warnings)
    {
        foreach (PdfWarning warning in warnings)
        {
            Warn($"{input}: {warning.Code}: {warning.Message}");
        }
    }
}
