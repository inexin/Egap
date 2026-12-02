using System.Globalization;
using System.Text;
using System.Text.Json;

using Egap.Cli.Host;
using Egap.Documents;

namespace Egap.Cli.Commands;

/// <summary>
/// What the commands that read e-mail share: telling an EML, EMLX or MSG message from other files, its text for <c>egap text</c>
/// and what <c>egap info</c> shows about it.
/// </summary>
internal static class EmailFiles
{
    /// <summary>Whether the file, by its contents and then its extension, is an e-mail message (EML, EMLX or MSG).</summary>
    public static bool IsMessage(string path)
    {
        return File.Exists(path) && Document.Identify(path) is DocumentFormatKind.Eml or DocumentFormatKind.Msg;
    }

    /// <summary>The message's text as it prints: the header block's lines, then the body.</summary>
    public static string Text(InputFile file)
    {
        Document document = EmailFormat.Load(file.Path!);
        StringBuilder text = new();
        foreach (Block block in document.Sections.SelectMany(s => s.Body.Blocks))
        {
            Lines(text, block);
        }

        return text.ToString();

        static void Lines(StringBuilder text, Block block)
        {
            switch (block)
            {
                case Paragraph paragraph:
                    text.Append(paragraph.GetText().Replace('\v', '\n').Replace('\r', '\n')).Append('\n');
                    break;
                case ContentControl control:
                    foreach (Block inner in control.Blocks)
                    {
                        Lines(text, inner);
                    }

                    break;
                case FlexContainer flex:
                    foreach (Block inner in flex.Items.SelectMany(i => i.Blocks))
                    {
                        Lines(text, inner);
                    }

                    break;
                case GridContainer grid:
                    foreach (Block inner in grid.Items.SelectMany(i => i.Blocks))
                    {
                        Lines(text, inner);
                    }

                    break;
                case Table table:
                    foreach (Row row in table.Rows)
                    {
                        foreach (Cell cell in row.Cells)
                        {
                            foreach (Block inner in cell.Blocks)
                            {
                                Lines(text, inner);
                            }
                        }
                    }

                    break;
            }
        }
    }

    /// <summary>One message. The date is as the message gives it.</summary>
    public sealed record Report(
        string Path,
        string Format,
        string? From,
        IReadOnlyList<string> To,
        IReadOnlyList<string> Cc,
        DateTimeOffset? Date,
        string? Subject,
        EmailImportance Importance,
        string Body,
        IReadOnlyList<(string Name, string Type, long Size)> Attachments);

    public static Report Read(InputFile file)
    {
        EmailMessage message = EmailFormat.ReadMessage(file.Path!);
        string format = message.MessageClass is not null ? "msg"
            : System.IO.Path.GetExtension(file.Path!).Equals(".emlx", StringComparison.OrdinalIgnoreCase) ? "emlx" : "eml";
        string body = message.HtmlBody is not null ? "html" : message.TextBody is not null ? "text" : "none";
        return new Report(
            file.Display,
            format,
            message.From is [var from, ..] ? from.ToString() : message.Sender?.ToString(),
            [.. message.To.Select(a => a.ToString())],
            [.. message.Cc.Select(a => a.ToString())],
            message.Date,
            message.Subject,
            message.Importance,
            body,
            [.. message.Attachments.Select(a => (a.FileName, a.ContentType, a.Size))]);
    }

    public static void WriteText(TextWriter output, Report report)
    {
        output.WriteLine($"{report.Path}: {report.Format.ToUpperInvariant()} message, {report.Body} body, {Count(report.Attachments.Count, "attachment")}");
        if (report.From is { } from)
        {
            output.WriteLine("  From: " + from);
        }

        if (report.To.Count > 0)
        {
            output.WriteLine("  To: " + string.Join("; ", report.To));
        }

        if (report.Cc.Count > 0)
        {
            output.WriteLine("  Cc: " + string.Join("; ", report.Cc));
        }

        if (report.Date is { } date)
        {
            output.WriteLine("  Date: " + date.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture));
        }

        output.WriteLine("  Subject: " + (report.Subject ?? ""));
        if (report.Importance != EmailImportance.Normal)
        {
            output.WriteLine("  Importance: " + report.Importance);
        }

        foreach ((string name, string type, long size) in report.Attachments)
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  Attachment: {name} ({type}, {size} bytes)"));
        }
    }

    public static void WriteJson(Utf8JsonWriter json, Report report)
    {
        json.WriteStartObject();
        json.WriteString("path", report.Path);
        json.WriteString("format", report.Format);
        json.WriteString("from", report.From);
        json.WriteStartArray("to");
        foreach (string to in report.To)
        {
            json.WriteStringValue(to);
        }

        json.WriteEndArray();
        json.WriteStartArray("cc");
        foreach (string cc in report.Cc)
        {
            json.WriteStringValue(cc);
        }

        json.WriteEndArray();
        if (report.Date is { } date)
        {
            json.WriteString("date", date.ToString("o", CultureInfo.InvariantCulture));
        }
        else
        {
            json.WriteNull("date");
        }

        json.WriteString("subject", report.Subject);
        json.WriteString("importance", report.Importance.ToString().ToLowerInvariant());
        json.WriteString("body", report.Body);
        json.WriteStartArray("attachments");
        foreach ((string name, string type, long size) in report.Attachments)
        {
            json.WriteStartObject();
            json.WriteString("name", name);
            json.WriteString("type", type);
            json.WriteNumber("size", size);
            json.WriteEndObject();
        }

        json.WriteEndArray();
        json.WriteEndObject();
    }

    private static string Count(int count, string noun) => $"{count.ToString(CultureInfo.InvariantCulture)} {noun}{(count == 1 ? string.Empty : "s")}";
}
