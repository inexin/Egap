using System.CommandLine;
using System.Globalization;

namespace Egap.Cli.Host;

/// <summary>
/// Where a command writes (CLI design conventions): <c>-o</c> with a file, a folder, a template such as
/// <c>out/{name}.pdf</c>, or <c>-</c> for standard output; inputs are never replaced without <c>--in-place</c>.
/// </summary>
internal sealed class OutputOptions
{
    public OutputOptions(bool inPlace = true, string part = "page")
    {
        Part = part;
        InPlace = inPlace ? new("--in-place") { Description = "Write each output over its input." } : null;
    }

    /// <summary>Gets the name of the template's part placeholder, such as <c>page</c> for <c>{page}</c>.</summary>
    public string Part { get; }

    public Option<string?> Output { get; } = new("--output", "-o")
    {
        Description = "Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output.",
        HelpName = "path",
    };

    public Option<bool>? InPlace { get; }

    /// <summary>Adds the options to a command.</summary>
    public void AddTo(Command command)
    {
        command.Options.Add(Output);
        if (InPlace is not null)
        {
            command.Options.Add(InPlace);
        }
    }

    /// <summary>Gets a value indicating whether <c>--in-place</c> was given.</summary>
    public bool IsInPlace(ParseResult result) => InPlace is not null && result.GetValue(InPlace);

    /// <summary>
    /// The output template, checked against the inputs: several inputs need a folder or a template that names each, and
    /// standard output takes one file. Throws <see cref="UsageException"/> when no output was given and none is in place.
    /// </summary>
    public OutputTemplate? Template(EgapSession session, ParseResult result, IReadOnlyList<InputFile> inputs, bool required = true, Func<InputFile, string>? extension = null)
    {
        string? text = result.GetValue(Output);
        if (text is null)
        {
            if (required && !IsInPlace(result))
            {
                throw new UsageException("No output: give -o with a file, a folder, a template such as out/{name}.pdf, or - for standard output.");
            }

            return null;
        }

        if (IsInPlace(result))
        {
            throw new UsageException("Give -o or --in-place, not both.");
        }

        OutputTemplate template = OutputTemplate.Parse(text, Part);
        if (inputs.Count > 1)
        {
            if (template.IsStdout)
            {
                throw new UsageException("-o - writes one file to standard output; with several inputs give a folder or a template such as out/{name}.pdf.");
            }

            if (!IsFolder(session, text, template) && !template.IsPerInput)
            {
                throw new UsageException($"{inputs.Count} inputs would all be written to '{text}'; give a folder or a template with {{name}}, such as out/{{name}}.pdf.");
            }

            RequireDistinct(session, template, inputs, extension);
        }

        return template;
    }

    /// <summary>How two output paths are told apart: as the file system most likely does.</summary>
    public static StringComparer PathComparer { get; } = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    /// <summary>
    /// Throws <see cref="UsageException"/> when two inputs would be written to the same path, such as two of one name from
    /// different folders into one folder, before anything is written. <paramref name="extension"/> gives the output's
    /// extension where it differs from input to input.
    /// </summary>
    public static void RequireDistinct(EgapSession session, OutputTemplate template, IReadOnlyList<InputFile> inputs, Func<InputFile, string>? extension = null)
    {
        if (template.IsStdout)
        {
            return;
        }

        bool folder = IsFolder(session, template.Text, template);
        Dictionary<string, InputFile> claimed = new(PathComparer);
        foreach (InputFile input in inputs)
        {
            string format = extension?.Invoke(input) ?? "out";
            string path = Path.GetFullPath(folder ? Path.Combine(template.Text, $"{input.Name}.{format}") : template.Resolve(input, format, 0), session.WorkingDirectory);
            if (!claimed.TryAdd(path, input) && claimed[path].Path != input.Path)
            {
                throw new UsageException($"{claimed[path].Display} and {input.Display} would be written to the same file; give a template that tells them apart, such as out/{{dir}}/{{name}}.pdf or out/{{index}}-{{name}}.pdf.");
            }
        }
    }

    /// <summary>
    /// The full path (or <c>-</c>) for one input: a folder gets <c>{name}.&lt;extension&gt;</c>; anything else is the
    /// template resolved. Refuses to write over an input unless in place.
    /// </summary>
    public static string PathFor(EgapSession session, OutputTemplate template, InputFile input, string extension, int part = 0)
    {
        if (template.IsStdout)
        {
            return "-";
        }

        string text = IsFolder(session, template.Text, template)
            ? Path.Combine(template.Text, $"{input.Name}.{extension}")
            : template.Resolve(input, extension, part);
        string path = session.ResolvePath(text);
        if (input.Path is { } own)
        {
            session.Claim(own, input.Display);
        }

        // In place, a file may be written over itself, but still not over another input.
        if (!(session.InPlace && input.Path is { } source && Batch.SamePath(path, source)))
        {
            RefuseInput(session, path, text);
        }

        return path;
    }

    /// <summary>Throws <see cref="UsageException"/> when a path names a file the run reads.</summary>
    public static void RefuseInput(EgapSession session, string path, string shown)
    {
        if (session.InputAt(path) is { } input)
        {
            throw new UsageException($"'{shown}' is the input {input}; egap never writes over an input unless --in-place is given.");
        }
    }

    /// <summary>
    /// Writes <paramref name="bytes"/> to <paramref name="path"/> without replacing anything: when the name is taken, the
    /// file gets -2, -3 and so on, up to <paramref name="last"/>. Returns the path written. <paramref name="next"/> keeps
    /// the number each name has come to, so that many files of one name do not search from the start again.
    /// </summary>
    public static string WriteNew(EgapSession session, string path, ReadOnlySpan<byte> bytes, Dictionary<string, int> next, int last = 10_000)
    {
        session.Paths?.Check(path);
        string folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        string temporary = Path.Combine(folder, $".{Path.GetFileName(path)}.{Environment.ProcessId}.{Environment.CurrentManagedThreadId}.{session.ToolName}-tmp");
        try
        {
            using (FileStream file = new(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            {
                file.Write(bytes);
            }

            for (int number = next.GetValueOrDefault(path, 1); number <= last; number++)
            {
                string candidate = number == 1 ? path
                    : Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(path)}-{number.ToString(CultureInfo.InvariantCulture)}{Path.GetExtension(path)}");
                if (IsTaken(candidate))
                {
                    continue;
                }

                try
                {
                    // Fails instead of replacing when another writer took the name since it was looked at.
                    File.Move(temporary, candidate, overwrite: false);
                }
                catch (IOException) when (IsTaken(candidate))
                {
                    continue;
                }

                next[path] = number + 1;
                session.Written.Enqueue(candidate);
                session.Info($"wrote {candidate}");
                return candidate;
            }

            throw new InvalidOperationException($"'{path}' and its numbered names are all taken; give another folder with -o.");
        }
        finally
        {
            File.Delete(temporary);
        }

        static bool IsTaken(string name) => File.Exists(name) || Directory.Exists(name) || new FileInfo(name).LinkTarget is not null;
    }

    /// <summary>The extension an output path asks for, lower case and without its dot, or <see langword="null"/>.</summary>
    public static string? ExtensionOf(OutputTemplate template)
    {
        if (template.IsStdout)
        {
            return null;
        }

        string extension = Path.GetExtension(template.Text).TrimStart('.').ToLowerInvariant();
        return extension.Length == 0 || extension.Contains('{', StringComparison.Ordinal) ? null : extension;
    }

    private static bool IsFolder(EgapSession session, string text, OutputTemplate template)
    {
        return text.EndsWith('/') || text.EndsWith('\\') || (!template.HasPlaceholders && Directory.Exists(session.ResolvePath(text)));
    }
}
