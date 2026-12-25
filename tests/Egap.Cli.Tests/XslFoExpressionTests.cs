using System.Diagnostics;

namespace Egap.Cli.Tests;

/// <summary>
/// XSL-FO whose expressions go up through many ancestors, converted by the tool in a process of its own: running out of
/// stack ends a process, which no test can catch from inside it.
/// </summary>
public sealed class XslFoExpressionTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("egap-fo").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    [Fact]
    public async Task ABlockDeepInTheFileMayTakeAValueFromItsAncestors()
    {
        string value = new string('(', 63) + "from-parent()" + new string(')', 63);
        string open = string.Concat(Enumerable.Repeat($"""<fo:block color="{value}">""", 250));
        string close = string.Concat(Enumerable.Repeat("</fo:block>", 250));
        File.WriteAllText(Path.Combine(folder, "deep.fo"), $"""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format">
              <fo:layout-master-set><fo:simple-page-master master-name="p"><fo:region-body/></fo:simple-page-master></fo:layout-master-set>
              <fo:page-sequence master-reference="p"><fo:flow flow-name="xsl-region-body">{open}x{close}</fo:flow></fo:page-sequence>
            </fo:root>
            """);

        ProcessStartInfo start = new("dotnet") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in (string[])[Path.Combine(AppContext.BaseDirectory, "Egap.Cli.dll"), "convert", "deep.fo", "-o", "deep.pdf"])
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        Task<string> error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        if (!process.WaitForExit(120_000))
        {
            process.Kill();
            Assert.Fail("The conversion did not end.");
        }

        string said = await output + await error;
        Assert.True(process.ExitCode == ExitCodes.Success, $"Exit {process.ExitCode}: {said[..Math.Min(2000, said.Length)]}");
        Assert.True(File.Exists(Path.Combine(folder, "deep.pdf")));
    }
}
