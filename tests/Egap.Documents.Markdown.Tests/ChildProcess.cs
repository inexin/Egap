using System.Diagnostics;

namespace Egap.Documents.Markdown.Tests;

/// <summary>Runs a test again in a process of its own, for input that would end the whole run if it went wrong.</summary>
internal static class ChildProcess
{
    private const string Marker = "EGAP_TEST_CHILD";

    /// <summary>In the child, runs <paramref name="body"/>; else starts the child and asserts it passed.</summary>
    public static void Run(Type type, string method, Action body)
    {
        if (Environment.GetEnvironmentVariable(Marker) == "1")
        {
            body();
            return;
        }

        ProcessStartInfo start = new("dotnet", ["exec", type.Assembly.Location, "-method", $"{type.FullName}.{method}"])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment[Marker] = "1";
        using Process process = Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromMinutes(2)))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("The child process did not finish.");
        }

        string text = output.Result + error.Result;
        Assert.True(process.ExitCode == 0 && text.Contains("Total: 1", StringComparison.Ordinal), text[..Math.Min(text.Length, 2000)]);
    }
}
