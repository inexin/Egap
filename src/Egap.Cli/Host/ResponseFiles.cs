using System.CommandLine;
using System.CommandLine.Parsing;

namespace Egap.Cli.Host;

/// <summary>
/// Which <c>@name</c> arguments are response files, whose lines become arguments. A tool call of an MCP server and a
/// workflow have none. On a command line an argument stays as written when it names a file or folder, has a wildcard, or is
/// the value of an option that names an output.
/// </summary>
internal static class ResponseFiles
{
    private static readonly HashSet<string> OutputOptionNames = new(StringComparer.Ordinal) { "-o", "--output", "--markup", "--redline", "--diff-images" };

    /// <summary>The parser configuration for arguments that are values, such as a workflow's: no response files.</summary>
    public static ParserConfiguration None() => new() { EnablePosixBundling = false, ResponseFileTokenReplacer = null };

    /// <summary>
    /// The parser configuration to parse <paramref name="args"/> with; <paramref name="output"/> is a further argument that
    /// names an output, such as the path of a <c>save</c> step.
    /// </summary>
    public static ParserConfiguration Configure(CliHostSession session, IReadOnlyList<string> args, string? output = null)
    {
        ParserConfiguration configuration = None();
        TryReplaceToken? read = new ParserConfiguration().ResponseFileTokenReplacer;
        if (session.Paths is not null || read is null)
        {
            return configuration;
        }

        HashSet<string> outputs = new(StringComparer.Ordinal);
        for (int i = 1; i < args.Count; i++)
        {
            if (OutputOptionNames.Contains(args[i - 1]) && args[i].StartsWith('@'))
            {
                outputs.Add(args[i][1..]);
            }
        }

        if (output is not null && output.StartsWith('@'))
        {
            outputs.Add(output[1..]);
        }

        configuration.ResponseFileTokenReplacer = (string name, out IReadOnlyList<string>? tokens, out string? error) =>
        {
            if (outputs.Contains(name) || name.AsSpan().ContainsAny('*', '?') || Path.Exists(Path.GetFullPath("@" + name, session.WorkingDirectory)))
            {
                tokens = null;
                error = null;
                return false;
            }

            return read(Path.GetFullPath(name, session.WorkingDirectory), out tokens, out error);
        };
        return configuration;
    }
}
