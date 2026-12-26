namespace Egap.Pdf.IO;

/// <summary>
/// Collects the warnings for one file, or throws them in strict mode. Thread safe, since lazy loading can run on any thread.
/// </summary>
internal sealed class WarningLog(bool strict)
{
    /// <summary>
    /// The most warnings kept; after that one <see cref="PdfWarningCode.TooManyWarnings"/> is added and the rest dropped,
    /// but for <see cref="PdfWarningCode.SignatureInvalidated"/>, which a caller stops a save by: those are kept, up to as
    /// many again.
    /// </summary>
    public const int MaxWarnings = 10_000;

    private readonly List<PdfWarning> warnings = [];
    private readonly Lock gate = new();
    private int kept;
    private int broken;

    public bool Strict { get; } = strict;

    /// <summary>A log that throws on every warning, for code that runs without a file.</summary>
    public static WarningLog StrictLog => new(strict: true);

    public int Count
    {
        get
        {
            lock (gate)
            {
                return warnings.Count;
            }
        }
    }

    /// <summary>Whether further warnings are dropped, so that a long loop need not make their messages.</summary>
    public bool IsFull
    {
        get
        {
            lock (gate)
            {
                return !Strict && kept > MaxWarnings;
            }
        }
    }

    /// <summary>Records a repair, or throws a <see cref="PdfException"/> in strict mode.</summary>
    public void Add(PdfWarningCode code, string message, long? offset = null, int? objectNumber = null)
    {
        if (Strict)
        {
            throw new PdfException(message, offset, objectNumber) { Code = code };
        }

        lock (gate)
        {
            if (code == PdfWarningCode.SignatureInvalidated)
            {
                if (broken < MaxWarnings)
                {
                    broken++;
                    warnings.Add(new PdfWarning(code, message, offset, objectNumber));
                }
            }
            else if (kept < MaxWarnings)
            {
                kept++;
                warnings.Add(new PdfWarning(code, message, offset, objectNumber));
            }
            else if (kept == MaxWarnings)
            {
                kept++;
                warnings.Add(new PdfWarning(PdfWarningCode.TooManyWarnings, $"More than {MaxWarnings} warnings; the rest were dropped."));
            }
        }
    }

    /// <summary>A copy of the warnings so far.</summary>
    public PdfWarning[] ToArray()
    {
        lock (gate)
        {
            return [.. warnings];
        }
    }
}
