namespace Egap.Pdf.IO;

/// <summary>
/// A temporary file a document moves finished streams into (<see cref="PdfPage.Flush"/>), so generating thousands of pages does
/// not hold every page's content and images in memory. Deleted when closed.
/// </summary>
internal sealed class ScratchFile : IDisposable
{
    private readonly FileStream file = Create();

    private readonly Lock gate = new();

    /// <summary>The file's path, for tests.</summary>
    internal string FilePath => file.Name;

    private static FileStream Create()
    {
        FileStreamOptions options = new()
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
            BufferSize = 64 * 1024,
            Options = FileOptions.DeleteOnClose,
        };
        if (!OperatingSystem.IsWindows())
        {
            // The content may belong to a document that is saved encrypted: only this user reads it.
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        return new FileStream(Path.Combine(Path.GetTempPath(), "egap-" + Guid.NewGuid().ToString("N") + ".tmp"), options);
    }

    /// <summary>Appends bytes; returns where they start.</summary>
    public long Append(ReadOnlySpan<byte> bytes)
    {
        lock (gate)
        {
            long at = file.Length;
            file.Position = at;
            file.Write(bytes);
            return at;
        }
    }

    /// <summary>Reads bytes written earlier.</summary>
    public byte[] Read(long offset, int length)
    {
        lock (gate)
        {
            byte[] bytes = new byte[length];
            file.Position = offset;
            file.ReadExactly(bytes);
            return bytes;
        }
    }

    public void Dispose()
    {
        file.Dispose();
    }
}

/// <summary>A stream's encoded bytes moved to the document's scratch file.</summary>
internal sealed class ScratchData(ScratchFile file, long offset, int length) : StreamData
{
    public override long Length => length;

    public override byte[] Read()
    {
        return file.Read(offset, length);
    }
}
