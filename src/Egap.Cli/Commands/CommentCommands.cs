using System.CommandLine;

using Egap.Cli.Host;
using Egap.Pdf;

namespace Egap.Cli.Commands;

/// <summary><c>egap comments export</c> and <c>import</c>: the comments of PDFs as FDF or XFDF.</summary>
internal static class CommentCommands
{
    public static Command Create(EgapSession session)
    {
        Command command = new("comments", "Export the comments of PDFs (notes, highlights, shapes, stamps, ink) as FDF or XFDF, or import them.");
        command.Subcommands.Add(Export(session));
        command.Subcommands.Add(new CommentsImportEdit().CreateCommand(session, "import"));
        return command;
    }

    /// <summary>FDF or XFDF by name or file extension.</summary>
    private static PdfFormDataFormat Format(string text, string what)
    {
        return text.ToLowerInvariant() switch
        {
            "fdf" => PdfFormDataFormat.Fdf,
            "xfdf" => PdfFormDataFormat.Xfdf,
            _ => throw new UsageException($"{what} '{text}' is not fdf or xfdf; only they carry comments."),
        };
    }

    private static Command Export(EgapSession session)
    {
        InputOptions inputs = new();
        OutputOptions output = new(inPlace: false);
        PageOption pages = new("The pages whose comments are exported");
        SecretOptions password = new("password", "password that opens encrypted inputs");
        Option<string?> format = new("--format", "-f") { Description = "fdf or xfdf; by default the extension of -o says, else xfdf.", HelpName = "format" };
        Command command = new("export", "Write the comments of PDFs as FDF or XFDF: to standard output, or with -o to a file per input.");
        inputs.AddTo(command);
        output.AddTo(command);
        command.Options.Add(format);
        command.Options.Add(pages.Pages);
        password.AddTo(command);
        command.SetAction(result =>
        {
            BatchOptions batch = inputs.Batch(session, result);
            List<InputFile> files = inputs.Expand(session, result);
            OutputTemplate? template = output.Template(session, result, files, required: false);
            if (template is null && files.Count > 1)
            {
                throw new UsageException("Several inputs need -o with a folder or a template such as out/{name}.xfdf.");
            }

            PdfFormDataFormat chosen = result.GetValue(format) is { } name ? Format(name, "--format")
                : template is not null && OutputOptions.ExtensionOf(template) is { } extension ? Format(extension, "The extension")
                : PdfFormDataFormat.Xfdf;
            PdfPageRange? range = pages.Range(result);
            string? secret = password.Read(session, result);
            return Batch.Run(session, files, batch, file =>
            {
                using PdfDocument document = PdfInput.Open(session, file, secret);
                IReadOnlyList<int> indices = PageOption.Indices(document, range);
                string path = template is null ? "-" : OutputOptions.PathFor(session, template, file, chosen.ToString().ToLowerInvariant());
                string? pdfName = file.Path is { } source ? Path.GetFileName(source) : null;
                int count = 0;
                Output.Write(session, path, stream =>
                {
                    PdfFormData data = document.ExportComments(indices);
                    data.FileName = pdfName;
                    count = data.Comments.Count;
                    data.Write(stream, chosen);
                });
                session.Info($"{file.Display}: exported {count} comment{(count == 1 ? string.Empty : "s")}");
                return path == "-" ? [] : [path];
            });
        });
        return command;
    }
}

/// <summary>
/// <c>egap comments import</c> and the <c>comments-import</c> step: the comments of an FDF or XFDF file added to their pages;
/// those already there by name are left out.
/// </summary>
internal sealed class CommentsImportEdit : Edit
{
    private readonly Option<string> _data = new("--data") { Description = "The FDF or XFDF file of comments.", HelpName = "file", Required = true };

    /// <inheritdoc/>
    public override string Name => "comments-import";

    /// <inheritdoc/>
    public override string Description => "Add the comments of an FDF or XFDF file to their pages; comments already there by name are left out.";

    /// <inheritdoc/>
    public override void AddTo(Command command)
    {
        command.Options.Add(_data);
    }

    /// <inheritdoc/>
    public override EditAction Bind(EgapSession session, ParseResult result)
    {
        string source = result.GetValue(_data)!;
        PdfFormData data;
        try
        {
            data = PdfFormData.Read(session.ResolvePath(source));
        }
        catch (PdfException error)
        {
            throw new UsageException($"{source}: {error.Message}");
        }

        if (data.Format is not PdfFormDataFormat.Fdf and not PdfFormDataFormat.Xfdf)
        {
            throw new UsageException($"{source} is not FDF or XFDF, the formats that carry comments.");
        }

        foreach (PdfWarning warning in data.Warnings)
        {
            session.Warn($"{source}: {warning.Message}");
        }

        return (document, context) =>
        {
            PdfCommentImportResult imported = document.ImportComments(data);
            if (imported.NotOnAPage.Count > 0)
            {
                session.Warn($"{context.File.Display}: {imported.NotOnAPage.Count} comment{(imported.NotOnAPage.Count == 1 ? " is" : "s are")} for pages the file does not have; skipped");
            }

            string present = imported.AlreadyPresent.Count > 0 ? $", {imported.AlreadyPresent.Count} already there" : string.Empty;
            session.Info($"{context.File.Display}: added {imported.Added.Count} comment{(imported.Added.Count == 1 ? string.Empty : "s")}{present}");
            return document;
        };
    }
}
