namespace Egap.Documents;

/// <summary>A file could not be read as the format it was given as: not a package, a part missing or malformed beyond repair.</summary>
public class DocumentException : Exception
{
    /// <summary>A document error with a message.</summary>
    public DocumentException(string message)
        : base(message)
    {
    }

    /// <summary>A document error with a message and the error that caused it.</summary>
    public DocumentException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// A file went past one of the reader's limits (Phase 6 design Q9: part sizes, entry counts, compression ratio, nesting), so
/// reading stopped instead of using unbounded memory or time. The limits are in the format's load options.
/// </summary>
public sealed class DocumentLimitException : DocumentException
{
    /// <summary>A limit error with a message.</summary>
    public DocumentLimitException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// A file is encrypted and could not be opened: no password was given, or none of those given was right. The load options
/// take the password (<see cref="DocumentLoadOptions.Password"/>, <see cref="DocxLoadOptions.Password"/>) and a callback that
/// asks for another one.
/// </summary>
public sealed class DocumentPasswordException : DocumentException
{
    /// <summary>A password error with a message, saying whether a password was given and was wrong.</summary>
    public DocumentPasswordException(string message, bool wrongPassword)
        : base(message)
    {
        WrongPassword = wrongPassword;
    }

    /// <summary>True when a password was given and was wrong; false when the file needs one and none was given.</summary>
    public bool WrongPassword { get; }
}

/// <summary>The limits a reader keeps to on untrusted files; the defaults suit any real document.</summary>
public sealed class DocumentLimits
{
    /// <summary>The most entries a package may have (default 10,000).</summary>
    public int MaxEntries { get; init; } = 10_000;

    /// <summary>The largest uncompressed part, in bytes (default 512 MiB).</summary>
    public long MaxPartSize { get; init; } = 512L * 1024 * 1024;

    /// <summary>
    /// The most uncompressed bytes in all parts together (default 2 GiB). What a DOCX file names more than once (a header
    /// several sections use, a note referred to again, an embedded RTF part) is read for each use; after the first, those
    /// reads may come to a 32nd of this, an RTF part counting sixteen times its size. Content an ODT file uses again and again
    /// (repeated cells, a header taken by one section after another) is held to a sixteenth of it.
    /// </summary>
    public long MaxTotalSize { get; init; } = 2L * 1024 * 1024 * 1024;

    /// <summary>The highest compression ratio a part over 1 MiB may have, against ZIP bombs (default 1,000).</summary>
    public double MaxCompressionRatio { get; init; } = 1000;

    /// <summary>How deep XML elements, tables and other structures may nest (default 256).</summary>
    public int MaxDepth { get; init; } = 256;

    /// <summary>
    /// The token a load that was given one checks as it reads: the limits travel to every reader, nested ones included, so the
    /// token goes with them. None on limits a caller made.
    /// </summary>
    internal CancellationToken Cancellation { get; private init; }

    /// <summary>These limits with <paramref name="cancellationToken"/> to check; these same limits when it cannot be cancelled.</summary>
    internal DocumentLimits WithCancellation(CancellationToken cancellationToken) => !cancellationToken.CanBeCanceled ? this : new DocumentLimits
    {
        MaxEntries = MaxEntries,
        MaxPartSize = MaxPartSize,
        MaxTotalSize = MaxTotalSize,
        MaxCompressionRatio = MaxCompressionRatio,
        MaxDepth = MaxDepth,
        Cancellation = cancellationToken,
    };
}
