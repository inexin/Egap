namespace Egap.Documents;

/// <summary>A file a document carries along (<see cref="Document.Attachments"/>), which a PDF export embeds.</summary>
/// <param name="Name">The file name the attachment is shown under, such as report.xlsx.</param>
/// <param name="Data">The file's bytes.</param>
public sealed record DocumentAttachment(string Name, ReadOnlyMemory<byte> Data)
{
    /// <summary>The file's media type, such as application/pdf, or null when it is not known.</summary>
    public string? ContentType { get; init; }

    /// <summary>When the file was last changed, or null when it is not known.</summary>
    public DateTimeOffset? Modified { get; init; }

    /// <summary>A description a PDF viewer shows beside the file, or null.</summary>
    public string? Description { get; init; }
}
