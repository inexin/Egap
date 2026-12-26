using System.CommandLine;
using System.Globalization;
using System.Text;

using Egap.Cli.Host;
using Egap.Pdf;

namespace Egap.Cli.Commands;

/// <summary><c>egap portfolio create</c>, <c>list</c> and <c>extract</c>: PDF portfolios, embedded files shown as the document.</summary>
internal static class PortfolioCommands
{
    /// <summary>The field types by their command-line names.</summary>
    private static readonly Dictionary<string, PdfPortfolioFieldType> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        ["text"] = PdfPortfolioFieldType.Text,
        ["date"] = PdfPortfolioFieldType.Date,
        ["number"] = PdfPortfolioFieldType.Number,
        ["filename"] = PdfPortfolioFieldType.FileName,
        ["description"] = PdfPortfolioFieldType.Description,
        ["size"] = PdfPortfolioFieldType.Size,
        ["modified"] = PdfPortfolioFieldType.ModificationDate,
        ["created"] = PdfPortfolioFieldType.CreationDate,
        ["compressed-size"] = PdfPortfolioFieldType.CompressedSize,
    };

    public static Command Create(EgapSession session)
    {
        Command command = new("portfolio", "Make, list and extract PDF portfolios: embedded files, in folders, that viewers show as the document.");
        command.Subcommands.Add(new PortfolioEdit().CreateCommand(session, "create"));
        command.Subcommands.Add(List(session));
        command.Subcommands.Add(Extract(session));
        return command;
    }

    /// <summary>A field type by its name, such as <c>text</c> or <c>modified</c>.</summary>
    internal static PdfPortfolioFieldType Type(string text)
    {
        return Types.TryGetValue(text, out PdfPortfolioFieldType type) ? type
            : throw new UsageException($"'{text}' is not a field type: {string.Join(", ", Types.Keys)}.");
    }

    /// <summary>A view by its name: details, tile or hidden.</summary>
    internal static PdfPortfolioView View(string text)
    {
        return text.ToLowerInvariant() switch
        {
            "details" => PdfPortfolioView.Details,
            "tile" => PdfPortfolioView.Tile,
            "hidden" => PdfPortfolioView.Hidden,
            _ => throw new UsageException($"--view '{text}' is not details, tile or hidden."),
        };
    }

    private static Command List(EgapSession session)
    {
        InputOptions inputs = new();
        SecretOptions password = new("password", "password that opens encrypted inputs");
        Command command = new("list", "List a portfolio: its view, columns, sort order and folders, and each file with its folder, size and values.");
        inputs.AddTo(command);
        password.AddTo(command);
        command.SetAction(result =>
        {
            BatchOptions batch = inputs.Batch(session, result);
            List<InputFile> files = inputs.Expand(session, result);
            string? secret = password.Read(session, result);
            string?[] texts = new string?[files.Count];
            int code = Batch.Run(session, files, batch, file =>
            {
                using PdfDocument document = PdfInput.Open(session, file, secret);
                texts[file.Index] = Describe(file.Display, document);
                return [];
            });

            foreach (string? text in texts)
            {
                session.Console.Text.Write(text);
            }

            return code;
        });
        return command;
    }

    private static string Describe(string display, PdfDocument document)
    {
        PdfPortfolio portfolio = document.Portfolio;
        StringBuilder text = new();
        if (!portfolio.IsPortfolio)
        {
            return text.Append(CultureInfo.InvariantCulture, $"{display}: not a portfolio, {document.Attachments.Count} attachments\n").ToString();
        }

        text.Append(CultureInfo.InvariantCulture, $"{display}: portfolio, {portfolio.View.ToString().ToLowerInvariant()} view, {document.Attachments.Count} files\n");
        IReadOnlyList<PdfPortfolioField> fields = portfolio.Fields;
        if (fields.Count > 0)
        {
            text.Append("  columns: ").AppendJoin(", ", fields.Select(f => $"{f.Label} ({f.Key}, {f.Type}{(f.Visible ? string.Empty : ", hidden")})")).Append('\n');
        }

        if (portfolio.Sort.Count > 0)
        {
            text.Append("  sort: ").AppendJoin(", ", portfolio.Sort.Select(s => s.Ascending ? s.Key : $"{s.Key} descending")).Append('\n');
        }

        if (portfolio.InitialFile is { } initial)
        {
            text.Append(CultureInfo.InvariantCulture, $"  opens: {initial}\n");
        }

        foreach (PdfAttachment attachment in document.Attachments)
        {
            string folder = portfolio.FolderOf(attachment)?.Path is { Length: > 0 } path ? path + "/" : string.Empty;
            string size = attachment.Size is long bytes ? $"{bytes.ToString(CultureInfo.InvariantCulture)} bytes" : "size unknown";
            List<string> values = [];
            foreach (PdfPortfolioField field in fields.Where(f => f.Type is PdfPortfolioFieldType.Text or PdfPortfolioFieldType.Date or PdfPortfolioFieldType.Number))
            {
                if (portfolio.GetValue(attachment, field.Key) is { } value)
                {
                    values.Add($"{field.Label}: {Format(value)}");
                }
            }

            text.Append(CultureInfo.InvariantCulture, $"  {folder}{attachment.FileName} ({size}){(values.Count > 0 ? "; " + string.Join("; ", values) : string.Empty)}\n");
        }

        return text.ToString();
    }

    private static string Format(object value)
    {
        return value switch
        {
            DateTimeOffset date => date.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            double number => number.ToString(CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty,
        };
    }

    private static Command Extract(EgapSession session)
    {
        InputOptions inputs = new();
        SecretOptions password = new("password", "password that opens encrypted inputs");
        Option<string?> output = new("--output", "-o") { Description = "The folder to write into, the portfolio's folders below it; with several inputs, a template such as out/{name}/.", HelpName = "folder", Required = true };
        Command command = new("extract", "Write a portfolio's files out, byte for byte, in folders as the portfolio has them.");
        inputs.AddTo(command);
        command.Options.Add(output);
        password.AddTo(command);
        command.SetAction(result =>
        {
            BatchOptions batch = inputs.Batch(session, result);
            List<InputFile> files = inputs.Expand(session, result);
            OutputTemplate folder = OutputTemplate.Parse(result.GetValue(output)!, "page");
            if (files.Count > 1 && !folder.IsPerInput)
            {
                throw new UsageException("With several inputs, give a folder template that names each, such as out/{name}/.");
            }

            string? secret = password.Read(session, result);
            return Batch.Run(session, files, batch, file =>
            {
                using PdfDocument document = PdfInput.Open(session, file, secret);
                string target = session.ResolvePath(folder.Resolve(file, "pdf"));
                List<string> written = [];
                foreach (PdfAttachment attachment in document.Attachments)
                {
                    // Names come from the file, so neither the folder path nor the file name may climb out of the target.
                    List<string> parts = [.. (document.Portfolio.FolderOf(attachment)?.Path ?? string.Empty).Split('/').Select(Safe).Where(p => p.Length > 0)];
                    string name = Safe(Path.GetFileName(attachment.FileName.Replace('\\', '/')));
                    if (name.Length == 0)
                    {
                        session.Warn($"{file.Display}: skipped a file with no usable name");
                        continue;
                    }

                    byte[] bytes = attachment.GetBytes() ?? throw new InvalidOperationException($"The file '{attachment.FileName}' has no data.");
                    string path = Path.Combine([target, .. parts, name]);
                    if (written.Contains(path, StringComparer.OrdinalIgnoreCase))
                    {
                        session.Warn($"{file.Display}: two files would be written to {path}; the second was skipped");
                        continue;
                    }

                    if (session.InputAt(path) is { } input)
                    {
                        throw new InvalidOperationException($"'{path}' is the input {input}; egap never writes over an input. Give another folder with -o.");
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    Output.Write(session, path, stream => stream.Write(bytes));
                    written.Add(path);
                }

                return written;
            });
        });
        return command;
    }

    /// <summary>A folder or file name with the characters a file system refuses replaced, and none that climbs a level.</summary>
    private static string Safe(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string clean = new([.. name.Select(c => invalid.Contains(c) || c == '/' || c == '\\' ? '_' : c)]);
        return clean.Trim() is "." or ".." ? string.Empty : clean.Trim();
    }
}

/// <summary>
/// <c>egap portfolio create</c> and the <c>portfolio</c> step: the input's pages become the cover and the files given are
/// embedded, in folders when a file is given as folder/sub=path.
/// </summary>
internal sealed class PortfolioEdit : Edit
{
    private readonly Option<string[]> _files = new("--file") { Description = "A file to put in the portfolio, or folder/sub=path to put it in a folder; give it more than once.", HelpName = "path", AllowMultipleArgumentsPerToken = false };
    private readonly Option<string?> _view = new("--view") { Description = "How viewers lay out the files: details (the default), tile or hidden.", HelpName = "view" };
    private readonly Option<string[]> _fields = new("--field") { Description = "A column, key:label:type, type one of text, date, number, filename, description, size, modified, created, compressed-size; give it more than once. Name, description, modified and size by default.", HelpName = "key:label:type", AllowMultipleArgumentsPerToken = false };
    private readonly Option<string[]> _sort = new("--sort") { Description = "Sort by a column key, key or key:desc; give it more than once for ties.", HelpName = "key", AllowMultipleArgumentsPerToken = false };
    private readonly Option<string?> _initial = new("--initial") { Description = "The file opened first, by its name; the cover by default.", HelpName = "name" };

    /// <inheritdoc/>
    public override string Name => "portfolio";

    /// <inheritdoc/>
    public override string Description => "Make a PDF portfolio: the input's pages become the cover and the files given are embedded, in folders if asked.";

    /// <inheritdoc/>
    public override void AddTo(Command command)
    {
        foreach (Option option in (Option[])[_files, _view, _fields, _sort, _initial])
        {
            command.Options.Add(option);
        }
    }

    /// <inheritdoc/>
    public override EditAction Bind(EgapSession session, ParseResult result)
    {
        List<(string Folder, string Name, byte[] Bytes, DateTimeOffset Modified)> files = [];
        foreach (string text in result.GetValue(_files) ?? [])
        {
            int equals = text.IndexOf('=', StringComparison.Ordinal);
            string folder = equals > 0 ? text[..equals].Trim('/') : string.Empty;
            string full = session.ResolvePath(equals > 0 ? text[(equals + 1)..] : text);
            files.Add((folder, Path.GetFileName(full), File.ReadAllBytes(full), new DateTimeOffset(File.GetLastWriteTimeUtc(full), TimeSpan.Zero)));
        }

        if (files.GroupBy(f => (string.Join('/', f.Folder.Split('/', StringSplitOptions.RemoveEmptyEntries)), f.Name)).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            throw new UsageException($"Two --file values are named {twice.Key.Name} in one folder, and one would replace the other; put one in a folder with folder=path.");
        }

        PdfPortfolioView view = result.GetValue(_view) is { } v ? PortfolioCommands.View(v) : PdfPortfolioView.Details;
        List<(string Key, string Label, PdfPortfolioFieldType Type)> fields = [.. (result.GetValue(_fields) ?? []).Select(text =>
        {
            string[] parts = text.Split(':');
            return parts.Length == 3 && parts[0].Length > 0
                ? (parts[0], parts[1], PortfolioCommands.Type(parts[2]))
                : throw new UsageException($"--field '{text}' is not key:label:type.");
        })];
        if (fields.Count == 0)
        {
            fields = [("name", "Name", PdfPortfolioFieldType.FileName), ("description", "Description", PdfPortfolioFieldType.Description), ("modified", "Modified", PdfPortfolioFieldType.ModificationDate), ("size", "Size", PdfPortfolioFieldType.Size)];
        }

        List<PdfPortfolioSortKey> sort = [.. (result.GetValue(_sort) ?? []).Select(text => text.EndsWith(":desc", StringComparison.OrdinalIgnoreCase)
            ? new PdfPortfolioSortKey(text[..^5], false)
            : new PdfPortfolioSortKey(text.EndsWith(":asc", StringComparison.OrdinalIgnoreCase) ? text[..^4] : text))];
        string? initial = result.GetValue(_initial);
        return (document, context) =>
        {
            PdfPortfolio portfolio = document.Portfolio;
            portfolio.Create(view);
            for (int i = 0; i < fields.Count; i++)
            {
                portfolio.AddField(fields[i].Key, fields[i].Label, fields[i].Type, order: i);
            }

            portfolio.Sort = sort;
            Dictionary<string, PdfPortfolioFolder> folders = portfolio.AllFolders().Where(f => f.Parent is not null).GroupBy(f => f.Path).ToDictionary(g => g.Key, g => g.First());
            List<PdfAttachment> added = [];
            foreach ((string folder, string name, byte[] bytes, DateTimeOffset modified) in files)
            {
                added.Add(portfolio.AddFile(name, bytes, Folder(portfolio, folders, folder), modified: modified));
            }

            if (initial is not null)
            {
                PdfAttachment first = added.FirstOrDefault(a => a.FileName == initial || a.Name == initial)
                    ?? document.Attachments.FirstOrDefault(a => a.FileName == initial || a.Name == initial)
                    ?? throw new InvalidOperationException($"--initial '{initial}' is not a file of the portfolio.");
                portfolio.InitialFile = first.Name;
            }

            session.Info($"{context.File.Display}: portfolio of {document.Attachments.Count} files");
            return document;
        };
    }

    /// <summary>The folder at a path, made with its parents as needed; null for the top.</summary>
    private static PdfPortfolioFolder? Folder(PdfPortfolio portfolio, Dictionary<string, PdfPortfolioFolder> folders, string path)
    {
        PdfPortfolioFolder? parent = null;
        string at = string.Empty;
        foreach (string part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            at = at.Length == 0 ? part : $"{at}/{part}";
            if (!folders.TryGetValue(at, out PdfPortfolioFolder? folder))
            {
                folder = portfolio.AddFolder(part, parent);
                folders[at] = folder;
            }

            parent = folder;
        }

        return parent;
    }
}
