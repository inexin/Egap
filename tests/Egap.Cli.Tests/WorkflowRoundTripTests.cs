using System.CommandLine;
using System.Text;
using System.Text.Json;

using Egap.Cli.Commands;
using Egap.Cli.Host;
using Egap.Pdf;

namespace Egap.Cli.Tests;

/// <summary>A workflow written by <c>--save-workflow</c> holds what each step was given and nothing else.</summary>
public sealed class WorkflowRoundTripTests : IDisposable
{
    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Fact]
    public void EveryStepAndOptionComesBackAsGiven()
    {
        EgapSession session = new(new CliConsole(() => new MemoryStream(), () => new MemoryStream(), TextWriter.Null, TextWriter.Null), _tool.Folder, _ => null);
        foreach (string name in Steps.Names)
        {
            Command command = Steps.CommandOf(name, out _, out _);
            string[] positional = command.Arguments.Count > 0 ? ["--", "x.pdf"] : [];
            RoundTrip(session, name, positional);
            foreach (Option option in command.Options)
            {
                // A password written as plain text is left out on purpose.
                if (option.Name.EndsWith("password", StringComparison.Ordinal))
                {
                    continue;
                }

                string[] given = option.ValueType == typeof(bool) ? [option.Name] : [option.Name, option.ValueType == typeof(bool?) ? "false" : "1"];
                RoundTrip(session, name, [.. given, .. positional]);
            }
        }
    }

    [Fact]
    public void ASwitchGivenWithoutItsValueIsSavedAsTrue()
    {
        Assert.Equal(ExitCodes.Success, _tool.Run("run", "--save-workflow", "w.json", "optimize", "--subset-fonts", "+", "save", "o.pdf").Code);

        Assert.Contains("\"subset-fonts\": \"true\"", File.ReadAllText(_tool.PathOf("w.json")), StringComparison.Ordinal);
    }

    [Fact]
    public void ASavedRedactWorkflowRemovesTheText()
    {
        _tool.Write("a.md", "# SECRET plans\n"u8.ToArray());
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "a.md", "-o", "a.pdf").Code);
        Assert.Equal(ExitCodes.Success, _tool.Run("run", "--save-workflow", "w.json", "redact", "--text", "SECRET", "+", "save", "o.pdf").Code);

        ToolRun run = _tool.Run("run", "a.pdf", "--workflow", "w.json");

        Assert.Equal(ExitCodes.Success, run.Code);
        using PdfDocument document = PdfDocument.Open(_tool.PathOf("o.pdf"));
        Assert.DoesNotContain("SECRET", document.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    private static void RoundTrip(EgapSession session, string name, string[] words)
    {
        using MemoryStream bytes = new();
        using (Utf8JsonWriter writer = new(bytes))
        {
            Steps.ToJson(writer, new StepWords(name, words), session);
        }

        using JsonDocument json = JsonDocument.Parse(Encoding.UTF8.GetString(bytes.ToArray()));
        StepWords back = Steps.FromJson(json.RootElement, "w.json");
        Assert.Equal($"{name} {string.Join(' ', words)}", $"{back.Name} {string.Join(' ', back.Words)}");
    }
}
