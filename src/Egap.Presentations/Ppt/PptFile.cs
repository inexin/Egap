using System.Buffers.Binary;

using Egap.Documents;
using Egap.Documents.Office;

namespace Egap.Presentations.Ppt;

/// <summary>
/// The streams of a PowerPoint 97-2003 file ([MS-PPT] 2.1): the compound file's "PowerPoint Document" stream with its
/// persist directory, built from the user edits the "Current User" stream leads to (the last save's first, each older one
/// filling in what newer ones did not write), the "Pictures" stream and the property sets.
/// </summary>
internal sealed class PptFile
{
    private const uint PlainToken = 0xE391C05F;
    private const uint EncryptedToken = 0xF3D1C4DF;
    private const int MaxEdits = 4096;

    private readonly Dictionary<int, int> persist = [];

    private PptFile(CompoundFile file, byte[] document, byte[] pictures)
    {
        Compound = file;
        Stream = document;
        Pictures = pictures;
    }

    public CompoundFile Compound { get; }

    /// <summary>The "PowerPoint Document" stream.</summary>
    public byte[] Stream { get; }

    /// <summary>The "Pictures" stream, empty when there is none.</summary>
    public byte[] Pictures { get; }

    /// <summary>The DocumentContainer the last user edit names.</summary>
    public PptRecord Document { get; private set; }

    /// <summary>Whether the file is encrypted: its user edit names a CryptSession10Container, or the Current User stream says so.</summary>
    public bool IsEncrypted { get; private set; }

    /// <summary>Whether a compound file is a PowerPoint 97-2003 file: it has a "PowerPoint Document" stream.</summary>
    public static bool IsPpt(CompoundFile file) => file.Find("PowerPoint Document") is { Type: CompoundFileEntryType.Stream };

    /// <summary>Reads the file's streams and persist directory.</summary>
    /// <exception cref="DocumentException">The file is not a PowerPoint 97-2003 file or its records are damaged.</exception>
    public static PptFile Read(CompoundFile file, DocumentLimits limits)
    {
        byte[] stream = file.ReadStream("PowerPoint Document") ?? throw new DocumentException("The compound file has no PowerPoint Document stream: it is not a PowerPoint 97-2003 file.");
        byte[] pictures = file.Find("Pictures") is { Type: CompoundFileEntryType.Stream } entry && entry.Size <= limits.MaxPartSize ? file.ReadStream(entry) : [];
        PptFile ppt = new(file, stream, pictures);
        ppt.ReadEdits(file.ReadStream("Current User"), limits);
        return ppt;
    }

    /// <summary>The record a persist object id points to, or an empty record.</summary>
    public PptRecord Persisted(int id) =>
        persist.TryGetValue(id, out int offset) ? PptRecord.At(Stream, offset, Stream.Length) : default;

    /// <summary>
    /// Follows the user edits from the one the Current User stream names (or, without that stream, the last UserEditAtom of
    /// the document stream) to the first, each one's persist directory adding the objects newer edits did not write.
    /// </summary>
    private void ReadEdits(byte[]? currentUser, DocumentLimits limits)
    {
        int edit = -1;
        if (currentUser is { Length: >= 20 })
        {
            PptRecord atom = PptRecord.At(currentUser, 0, currentUser.Length);
            if (atom.Type == PptTypes.CurrentUserAtom && atom.Length >= 12)
            {
                uint token = atom.U32(4);
                IsEncrypted = token == EncryptedToken;
                if (token is PlainToken or EncryptedToken)
                {
                    edit = (int)Math.Min(atom.U32(8), int.MaxValue);
                }
            }
        }

        if (edit < 0 || PptRecord.At(Stream, edit, Stream.Length).Type != PptTypes.UserEditAtom)
        {
            edit = LastUserEdit();
        }

        int documentId = -1, cryptId = -1;
        HashSet<int> seen = [];
        for (int i = 0; i < MaxEdits && edit >= 0 && seen.Add(edit); i++)
        {
            PptRecord user = PptRecord.At(Stream, edit, Stream.Length);
            if (user.Type != PptTypes.UserEditAtom || user.Length < 28)
            {
                break;
            }

            if (documentId < 0)
            {
                documentId = (int)user.U32(16);
                if (user.Length >= 32)
                {
                    cryptId = (int)user.U32(28);
                }
            }

            ReadDirectory((int)Math.Min(user.U32(12), int.MaxValue), limits);
            uint last = user.U32(8);
            edit = last == 0 || last >= Stream.Length ? -1 : (int)last;
        }

        if (cryptId > 0 && Persisted(cryptId).Type == PptTypes.CryptSession10Container)
        {
            IsEncrypted = true;
        }

        if (IsEncrypted)
        {
            return;
        }

        Document = Persisted(documentId);
        if (Document.Type != PptTypes.Document)
        {
            // A damaged directory: the first DocumentContainer of the stream stands in.
            Document = FirstOfType(PptTypes.Document);
        }

        if (Document.IsEmpty)
        {
            throw new DocumentException("The PowerPoint Document stream has no DocumentContainer: the file is damaged.");
        }
    }

    /// <summary>A PersistDirectoryAtom's entries ([MS-PPT] 2.3.4): a 20-bit first id and 12-bit count, then the count's offsets.</summary>
    private void ReadDirectory(int at, DocumentLimits limits)
    {
        PptRecord directory = PptRecord.At(Stream, at, Stream.Length);
        if (directory.Type != PptTypes.PersistDirectoryAtom)
        {
            return;
        }

        int offset = 0;
        while (offset + 4 <= directory.Length)
        {
            uint head = directory.U32(offset);
            int first = (int)(head & 0xFFFFF), count = (int)(head >> 20);
            offset += 4;
            for (int i = 0; i < count && offset + 4 <= directory.Length; i++, offset += 4)
            {
                if (persist.Count > limits.MaxEntries)
                {
                    throw new DocumentLimitException($"The presentation has more than {limits.MaxEntries} persist objects.");
                }

                // An older edit's entry fills in only what newer edits did not write.
                persist.TryAdd(first + i, (int)Math.Min(directory.U32(offset), int.MaxValue));
            }
        }
    }

    /// <summary>The offset of the stream's last top-level UserEditAtom, or -1.</summary>
    private int LastUserEdit()
    {
        int found = -1;
        int at = 0;
        while (at + 8 <= Stream.Length)
        {
            PptRecord record = PptRecord.At(Stream, at, Stream.Length);
            if (record.IsEmpty)
            {
                break;
            }

            if (record.Type == PptTypes.UserEditAtom)
            {
                found = at;
            }

            at = record.End;
        }

        return found;
    }

    private PptRecord FirstOfType(int type)
    {
        int at = 0;
        while (at + 8 <= Stream.Length)
        {
            PptRecord record = PptRecord.At(Stream, at, Stream.Length);
            if (record.IsEmpty)
            {
                break;
            }

            if (record.Type == type)
            {
                return record;
            }

            at = record.End;
        }

        return default;
    }

    /// <summary>Reads a little-endian 32-bit value of a span, 0 past its end.</summary>
    internal static int Int(ReadOnlySpan<byte> data, int at) => at >= 0 && at + 4 <= data.Length ? BinaryPrimitives.ReadInt32LittleEndian(data[at..]) : 0;
}
