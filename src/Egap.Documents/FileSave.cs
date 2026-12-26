namespace Egap.Documents;

/// <summary>
/// Saving to a path: the new file is written beside the one there and takes its place only once it is whole, so a save that
/// fails leaves the old file as it was.
/// </summary>
internal static class FileSave
{
    public static T To<T>(string path, Func<Stream, T> write)
    {
        (string target, string temporary, bool exists, FileStream? output) = Open(path, FileOptions.None);
        if (output is null)
        {
            using FileStream direct = File.Create(target);
            return write(direct);
        }

        try
        {
            T result;
            using (output)
            {
                result = write(output);
            }

            Put(temporary, target, exists);
            return result;
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    /// <summary>As <see cref="To{T}"/>, writing asynchronously: a write that fails or is cancelled leaves the old file as it was.</summary>
    public static async Task ToAsync(string path, Func<Stream, Task> write)
    {
        (string target, string temporary, bool exists, FileStream? output) = Open(path, FileOptions.Asynchronous);
        if (output is null)
        {
            FileStream direct = File.Create(target, 1 << 16, FileOptions.Asynchronous);
            await using (direct.ConfigureAwait(false))
            {
                await write(direct).ConfigureAwait(false);
            }

            return;
        }

        try
        {
            await using (output.ConfigureAwait(false))
            {
                await write(output).ConfigureAwait(false);
            }

            Put(temporary, target, exists);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    /// <summary>
    /// The file <paramref name="path"/> leads to, and a new file beside it to write first; no stream where the file itself
    /// must be written.
    /// </summary>
    private static (string Target, string Temporary, bool Exists, FileStream? Output) Open(string path, FileOptions options)
    {
        string target = new FileInfo(path).LinkTarget is null ? path : File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;
        bool exists = File.Exists(target);
        if (exists)
        {
            // A file that cannot be written (read-only, or open elsewhere) is refused here, as writing over it would be.
            // Readers may hold it: on Unix an unshared open locks them out, though writing over the file would not.
            new FileStream(target, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete).Dispose();
        }

        string directory = Path.GetDirectoryName(Path.GetFullPath(target)) ?? ".";
        string temporary = Path.Combine(directory, $".{Guid.NewGuid():N}.tmp");
        FileStream? output = null;
        if (!target.StartsWith("/dev/", StringComparison.Ordinal))
        {
            try
            {
                output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 4096, options);
            }
            catch (UnauthorizedAccessException)
            {
                // A folder that takes no new file: only the file itself can be written.
            }
        }

        return (target, temporary, exists, output);
    }

    private static void Put(string temporary, string target, bool exists)
    {
        if (exists && !OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(temporary, File.GetUnixFileMode(target));
        }
        else if (exists)
        {
            try
            {
                // Keeps the old file's permissions and attributes.
                File.Replace(temporary, target, destinationBackupFileName: null);
                return;
            }
            catch (Exception e) when (e is IOException or PlatformNotSupportedException or UnauthorizedAccessException)
            {
                // Some file systems cannot replace; the move below does, and throws if it cannot either.
            }
        }

        File.Move(temporary, target, overwrite: true);
    }
}
