using Egap.Documents;
using Egap.Documents.Docx;

namespace Egap.Spreadsheets.Xlsx;

/// <summary>
/// What a load has read of a package's parts. A part is read once at no cost here, as the package's limits count it; reading
/// it again, for a second sheet, chart or link that names it, comes out of one budget for the whole file: a 128th of
/// <see cref="DocumentLimits.MaxTotalSize"/>.
/// </summary>
internal sealed class PartReads(DocumentLimits limits)
{
    /// <summary>What a repeated read costs at least, whatever the part's size.</summary>
    private const int Least = 1024;

    private readonly HashSet<OpcPart> read = [];
    private long left = limits.MaxTotalSize / 128;

    /// <summary>Counts a read of <paramref name="part"/>.</summary>
    /// <exception cref="DocumentLimitException">Parts have been read again past the budget.</exception>
    public void Count(OpcPart part)
    {
        if (!read.Add(part) && (left -= Math.Max(part.Data.Length, Least)) < 0)
        {
            throw new DocumentLimitException(
                $"Part {part.Name} is named too often: parts read more than once add up to more than the limit of {limits.MaxTotalSize / 128} bytes.");
        }
    }
}
