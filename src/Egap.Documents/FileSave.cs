namespace Egap.Documents;

/// <summary>
/// Saving to a path: the new file is written beside the one there and takes its place only once it is whole, so a save that
/// fails leaves the old file as it was.
/// </summary>
internal static class FileSave
{
    public static T To<T>(string path, Func<Stream, T> write)
    {
        string target = new FileInfo(path).LinkTarget is null ? path : File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;
        bool exists = File.Exists(target);
        if (exists)
        {
            // A file that cannot be written (read-only, or open elsewhere) is refused here, as writing over it would be.
            new FileStream(target, FileMode.Open, FileAccess.Write, FileShare.None).Dispose();
        }

        string directory = Path.GetDirectoryName(Path.GetFullPath(target)) ?? ".";
        string temporary = Path.Combine(directory, $".{Guid.NewGuid():N}.tmp");
        FileStream? output = null;
        if (!target.StartsWith("/dev/", StringComparison.Ordinal))
        {
            try
            {
                output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write);
            }
            catch (UnauthorizedAccessException)
            {
                // A folder that takes no new file: only the file itself can be written.
            }
        }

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
