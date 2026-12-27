using System.CommandLine;
using System.Globalization;

using Egap.Cli.Host;
using Egap.Pdf;

namespace Egap.Cli.Commands;

/// <summary>
/// <c>egap pages</c> and the <c>pages</c> step: select, reorder, rotate, delete and insert pages, and set page labels, in that
/// order. An edit keeps the file's signatures where it can, appending the change (CLI design Q10); a page chosen twice is
/// copied within the document.
/// </summary>
internal sealed class PagesEdit : Edit
{
    private readonly Option<string?> _select = new("--select") { Description = "Keep these pages in this order, such as 3,1,2 or 1-z,x5; a page named twice is copied.", HelpName = "range" };
    private readonly Option<string?> _delete = new("--delete") { Description = "Remove these pages, such as 1 or 4-6.", HelpName = "range" };
    private readonly Option<string[]> _rotate = new("--rotate")
    {
        Description = "Turn pages by 90, 180 or 270 degrees (or -90), all of them or those after a colon: 90 or 90:2-4; give it more than once.",
        HelpName = "angle[:range]",
        AllowMultipleArgumentsPerToken = false,
    };

    private readonly Option<string[]> _blank = new("--blank")
    {
        Description = "Insert a blank page, the size of its neighbour, before this page number, or at the end with end; give it more than once.",
        HelpName = "page|end",
        AllowMultipleArgumentsPerToken = false,
    };

    private readonly Option<string[]> _label = new("--label")
    {
        Description = "Number pages from a page on: page:style[:prefix[:first]], style D (1, 2), r (i, ii), R (I, II), a, A or none, such as 1:r or 5:D::1; give it more than once.",
        HelpName = "label",
        AllowMultipleArgumentsPerToken = false,
    };

    /// <inheritdoc/>
    public override string Name => "pages";

    /// <inheritdoc/>
    public override string Description => "Select, reorder, rotate, delete and insert pages, and set page labels, applied in that order.";

    /// <inheritdoc/>
    public override void AddTo(Command command)
    {
        command.Options.Add(_select);
        command.Options.Add(_delete);
        command.Options.Add(_rotate);
        command.Options.Add(_blank);
        command.Options.Add(_label);
    }

    /// <inheritdoc/>
    public override EditAction Bind(EgapSession session, ParseResult result)
    {
        PdfPageRange? selected = PageOption.Parse(result.GetValue(_select), "--select");
        PdfPageRange? deleted = PageOption.Parse(result.GetValue(_delete), "--delete");
        List<(int Angle, PdfPageRange? Range)> turns = [.. (result.GetValue(_rotate) ?? []).Select(Turn)];
        string[] blanks = result.GetValue(_blank) ?? [];
        List<PdfPageLabelRange> labels = [.. (result.GetValue(_label) ?? []).Select(Label)];
        if (selected is null && deleted is null && turns.Count == 0 && blanks.Length == 0 && labels.Count == 0)
        {
            throw new UsageException("Nothing to do: give --select, --delete, --rotate, --blank or --label.");
        }

        return (document, _) =>
        {
            if (selected is not null)
            {
                Select(document, PageOption.Indices(document, selected));
            }

            if (deleted is not null)
            {
                foreach (int index in PageOption.Indices(document, deleted).Distinct().OrderDescending())
                {
                    document.Pages.RemoveAt(index);
                }
            }

            foreach ((int angle, PdfPageRange? range) in turns)
            {
                foreach (int index in PageOption.Indices(document, range).Distinct())
                {
                    PdfPage page = document.Pages[index];
                    page.Rotate = ((page.Rotate + angle) % 360 + 360) % 360;
                }
            }

            foreach (string at in blanks)
            {
                Insert(document, at);
            }

            foreach (PdfPageLabelRange range in labels)
            {
                if (range.StartIndex >= document.Pages.Count)
                {
                    throw new InvalidOperationException($"--label starts at page {range.StartIndex + 1}, but the file has {document.Pages.Count} pages.");
                }

                document.Pages.SetLabelRange(range);
            }

            return document;
        };
    }

    /// <summary>
    /// Keeps the chosen pages in the chosen order, in the document itself: pages are removed and moved, and a page chosen
    /// again is copied. So the save stays incremental, and the file keeps its encryption, information and signatures.
    /// </summary>
    private static void Select(PdfDocument document, IReadOnlyList<int> chosen)
    {
        PdfPage[] order = [.. chosen.Select(index => document.Pages[index])];
        PdfPage[] pages = [.. order.Distinct()];
        for (int index = document.Pages.Count - 1; index >= 0; index--)
        {
            if (!pages.Contains(document.Pages[index]))
            {
                document.Pages.RemoveAt(index);
            }
        }

        for (int target = 0; target < pages.Length; target++)
        {
            int from = document.Pages.IndexOf(pages[target]);
            if (from != target)
            {
                document.Pages.Move(from, target);
            }
        }

        if (order.Length > pages.Length)
        {
            Repeat(document, order);
        }
    }

    /// <summary>
    /// Copies each page named again into its place. A copy's links lead to the same pages as the original's, and its form
    /// fields join the form under new names.
    /// </summary>
    private static void Repeat(PdfDocument document, PdfPage[] order)
    {
        Egap.Pdf.Writing.ObjectCopier copier = document.CopierFor(document);

        // Every page leads to itself; only the one being copied leads to its copy.
        foreach (PdfPage page in document.Pages)
        {
            if (page.Reference is PdfReference reference)
            {
                copier.UnmapPage(reference);
                copier.MapPage(reference, reference);
            }
        }

        HashSet<PdfPage> seen = [];
        for (int at = 0; at < order.Length; at++)
        {
            if (!seen.Add(order[at]))
            {
                PdfReference? own = order[at].Reference;
                if (own is not null)
                {
                    copier.UnmapPage(own);
                }

                PdfPage copy = document.Pages.Import(document, [document.Pages.IndexOf(order[at])], at)[0];
                Egap.Pdf.Pages.ImportExtras.Fields(document, copier, copy.Annotations.Where(a => a is PdfWidgetAnnotation && !IsSignature(a.Dictionary)), PdfImportOptions.Default, null);
                if (own is not null)
                {
                    copier.UnmapPage(own);
                    copier.MapPage(own, own);
                }
            }
        }
    }

    /// <summary>Whether a widget belongs to a signature field: a copy of it is left out of the form, as it signs nothing.</summary>
    private static bool IsSignature(PdfDictionary widget)
    {
        PdfDictionary? field = widget;
        for (int depth = 0; field is not null && depth < 32; depth++, field = field.Get<PdfDictionary>("Parent"))
        {
            if (field.GetName("FT") is { } type)
            {
                return type.Value == "Sig";
            }
        }

        return false;
    }

    private static void Insert(PdfDocument document, string at)
    {
        int count = document.Pages.Count;
        int index = at.Equals("end", StringComparison.OrdinalIgnoreCase) ? count
            : int.TryParse(at, NumberStyles.None, CultureInfo.InvariantCulture, out int page) && page >= 1 ? page - 1
            : throw new UsageException($"--blank '{at}' is not a page number or end.");
        if (index > count)
        {
            throw new InvalidOperationException($"--blank {at}: the file has {count} pages.");
        }

        PdfRectangle? size = count == 0 ? null : document.Pages[Math.Min(index, count - 1)].MediaBox;
        document.Pages.InsertBlank(index, size);
    }

    private static (int Angle, PdfPageRange? Range) Turn(string text)
    {
        int colon = text.IndexOf(':', StringComparison.Ordinal);
        string angle = colon < 0 ? text : text[..colon];
        PdfPageRange? range = colon < 0 ? null : PageOption.Parse(text[(colon + 1)..], "--rotate");
        return int.TryParse(angle, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int degrees) && degrees % 90 == 0
            ? (degrees, range)
            : throw new UsageException($"--rotate '{text}' does not turn by a multiple of 90 degrees, such as 90 or 180:2-4.");
    }

    private static PdfPageLabelRange Label(string text)
    {
        string[] parts = text.Split(':');
        if (parts.Length is < 2 or > 4 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int page) || page < 1)
        {
            throw new UsageException($"--label '{text}' is not page:style[:prefix[:first]], such as 1:r or 5:D::1.");
        }

        PdfPageLabelStyle style = parts[1] switch
        {
            "D" => PdfPageLabelStyle.Arabic,
            "r" => PdfPageLabelStyle.LowerRoman,
            "R" => PdfPageLabelStyle.UpperRoman,
            "a" => PdfPageLabelStyle.LowerLetters,
            "A" => PdfPageLabelStyle.UpperLetters,
            "none" or "" => PdfPageLabelStyle.None,
            _ => throw new UsageException($"--label '{text}': the style is D, r, R, a, A or none."),
        };
        int first = 1;
        if (parts.Length == 4 && (!int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out first) || first < 1))
        {
            throw new UsageException($"--label '{text}': the first number must be 1 or more.");
        }

        string? prefix = parts.Length >= 3 && parts[2].Length > 0 ? parts[2] : null;
        return new PdfPageLabelRange(page - 1, style, prefix, first);
    }
}
