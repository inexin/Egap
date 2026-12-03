using Egap.Pdf;

namespace Egap.Documents.Pdf;

/// <summary>A PDF file to append after a converted document (<see cref="PdfConvertOptions.AppendPdfs"/>), with how.</summary>
/// <param name="Path">The PDF file.</param>
/// <param name="Options">Which pages, and what the PDF keeps; null for every page with its form fields and links.</param>
public sealed record PdfAppendFile(string Path, PdfAppendOptions? Options = null);

/// <summary>How <see cref="DocumentBuilder.AppendPdf(string, PdfAppendOptions?)"/> appends the pages of a PDF file.</summary>
public sealed class PdfAppendOptions
{
    /// <summary>The defaults: every page, with its form fields and links.</summary>
    public static PdfAppendOptions Default { get; } = new();

    /// <summary>The pages to append, in the order given; null for every page.</summary>
    public PdfPageRange? Pages { get; init; }

    /// <summary>
    /// Whether a PDF export keeps the pages' form fields fillable, joined to the output's form; on by default. When off, the
    /// fields are drawn as they look, and cannot be filled.
    /// </summary>
    public bool KeepFormFields { get; init; } = true;

    /// <summary>
    /// Whether a PDF export keeps the pages' links; on by default. A link to another page of the file leads to where that page
    /// is appended, and is left out when the page is not appended.
    /// </summary>
    public bool KeepLinks { get; init; } = true;

    /// <summary>
    /// The alternative text of each page's picture, for tagged and PDF/UA output; <c>{0}</c> stands for the page number in the
    /// file. Null for none.
    /// </summary>
    public string? Description { get; init; }
}
