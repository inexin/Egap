namespace Egap.Documents;

/// <summary>
/// How <see cref="Document.UpdateFields(FieldUpdateOptions)"/> and <see cref="Field.Update(FieldUpdateOptions)"/> update
/// fields.
/// </summary>
public sealed record FieldUpdateOptions
{
    /// <summary>Gets the time DATE and TIME show; null (the default) for the current time.</summary>
    public DateTimeOffset? Now { get; init; }

    /// <summary>
    /// Gets what finds the document an INCLUDETEXT field includes, or null (the default) to leave every INCLUDETEXT field's
    /// result as it is. Egap reads no file and opens no address for an INCLUDETEXT field on its own: only this resolver
    /// does, so an untrusted document cannot make the update read files. Return null for an include the resolver refuses
    /// or cannot find, and the field keeps its result. <see cref="FieldIncludes.FromFolder"/> makes one that reads only
    /// files under one folder.
    /// </summary>
    public Func<FieldInclude, Document?>? IncludeResolver { get; init; }

    /// <summary>
    /// The most characters one update writes into results: a result over 1,024 characters that would go past it is left as
    /// it was, and so are the REF and STYLEREF fields after it. A tab or break counts as 100 characters.
    /// </summary>
    internal int MaxResultCharacters { get; init; } = 16 * 1024 * 1024;

    /// <summary>
    /// The most one update spends on the operands of IF and formula fields (wildcard steps and characters read): when it is
    /// used up, the fields of these kinds still to come are left as they were.
    /// </summary>
    internal long MaxOperandWork { get; init; } = 200_000_000;
}

/// <summary>What an INCLUDETEXT field asks for, as <see cref="FieldUpdateOptions.IncludeResolver"/> gets it.</summary>
/// <param name="Path">The file name or path in the field code, as written there (Word's doubled backslashes made single).</param>
/// <param name="Bookmark">The bookmark whose text the field includes, or null for the whole document.</param>
/// <param name="Including">
/// The include whose text holds this field when it is nested in an included document, or null for a field of the document
/// being updated.
/// </param>
public sealed record FieldInclude(string Path, string? Bookmark, FieldInclude? Including)
{
    /// <summary>How deep the include is nested: 0 for a field of the document being updated.</summary>
    public int Depth => Including is null ? 0 : Including.Depth + 1;
}

/// <summary>Include resolvers for <see cref="FieldUpdateOptions.IncludeResolver"/>.</summary>
public static class FieldIncludes
{
    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".docx", ".dotx", ".docm", ".dotm", ".doc", ".dot", ".rtf", ".odt", ".ott", ".fodt", ".fott", ".html", ".htm", ".xhtml",
        ".md", ".markdown", ".txt", ".text",
    };

    /// <summary>
    /// A resolver that loads included documents with <see cref="Document.Load(string)"/> from under
    /// <paramref name="folder"/> only. A relative path is taken from the folder; a path that, made full, is not inside it
    /// (<c>..</c>, another drive, a rooted path), that passes through a symbolic link or junction, that is a UNC path or an
    /// address (<c>https:</c>, <c>file:</c>), or whose extension is not a word-processing or text document's (.docx, .doc,
    /// .rtf, .odt, .html, .md, .txt and their template kinds) gets null, as does a file that is missing or cannot be read.
    /// </summary>
    /// <remarks>A backslash in the path separates folders on every system, as in Word's field codes.</remarks>
    /// <param name="folder">The folder included files must be in; its subfolders count.</param>
    public static Func<FieldInclude, Document?> FromFolder(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        string root = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(folder));
        return include =>
        {
            ArgumentNullException.ThrowIfNull(include);
            if (PathUnder(root, include.Path) is not { } path)
            {
                return null;
            }

            try
            {
                return Document.Load(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or DocumentException or InvalidDataException or NotSupportedException)
            {
                return null;
            }
        };
    }

    /// <summary>The full path <paramref name="path"/> names under <paramref name="root"/>, or null when it is refused.</summary>
    internal static string? PathUnder(string root, string path, Func<string, string>? fullPath = null)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains("://", StringComparison.Ordinal) || path.StartsWith(@"\\", StringComparison.Ordinal)
            || path.StartsWith("//", StringComparison.Ordinal) || path.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
            || path.IndexOfAny(System.IO.Path.GetInvalidPathChars()) >= 0 || path.LastIndexOf(':') is > 1 || path.IndexOf(':') is 0)
        {
            // Addresses, UNC paths, other streams of a file ("a.docx:x") and characters no path holds.
            return null;
        }

        // Word writes field code paths with backslashes; where a backslash is a file name character it is made a
        // separator first, so a path such as "..\x.docx" is checked as the escape it is on every system.
        if (System.IO.Path.DirectorySeparatorChar != '\\')
        {
            path = path.Replace('\\', System.IO.Path.DirectorySeparatorChar);
        }

        string? full;
        try
        {
            full = Pdf.PdfConvert.FullPathIn(root, path, fullPath);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        StringComparison comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (full is null || !full.StartsWith(root + System.IO.Path.DirectorySeparatorChar, comparison) || !DocumentExtensions.Contains(System.IO.Path.GetExtension(full)))
        {
            return null;
        }

        // Every step below the folder must be a plain directory or file: a link or junction could lead out of it.
        for (string? step = full; step is not null && step.Length > root.Length; step = System.IO.Path.GetDirectoryName(step))
        {
            FileSystemInfo info = step == full ? new FileInfo(step) : new DirectoryInfo(step);
            if (!info.Exists || info.LinkTarget is not null || (info.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                return null;
            }
        }

        return full;
    }
}
