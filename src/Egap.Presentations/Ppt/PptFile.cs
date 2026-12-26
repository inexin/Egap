using System.Buffers.Binary;

using Egap.Documents;
using Egap.Documents.Doc;
using Egap.Documents.Office;

namespace Egap.Presentations.Ppt;

/// <summary>
/// The streams of a PowerPoint 97-2003 file ([MS-PPT] 2.1): the compound file's "PowerPoint Document" stream with its
/// persist directory, built from the user edits the "Current User" stream leads to (the last save's first, each older one
/// filling in what newer ones did not write), the "Pictures" stream and the property sets. An encrypted file ([MS-PPT]
/// 2.3.7, RC4 CryptoAPI) is decrypted with its password: each persist object with the key of its id, the Pictures stream's
/// records field by field with the key of block 0, and the summary information from the "EncryptedSummary" stream.
/// </summary>
internal sealed class PptFile
{
    private const uint PlainToken = 0xE391C05F;
    private const uint EncryptedToken = 0xF3D1C4DF;
    private const int MaxEdits = 4096;

    private readonly Dictionary<int, int> persist = [];

    // The persist directories read, and how many entries they held: each entry is four bytes of the stream.
    private readonly HashSet<int> directories = [];
    private long entries;
    private int documentId = -1;
    private int cryptId = -1;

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
    public byte[] Pictures { get; private set; }

    /// <summary>The summary information property set: the "\u0005SummaryInformation" stream, or an encrypted file's from its "EncryptedSummary" stream; null when there is none.</summary>
    public byte[]? Summary { get; private set; }

    /// <summary>The DocumentContainer the last user edit names.</summary>
    public PptRecord Document { get; private set; }

    /// <summary>Whether the file is encrypted: its user edit names a CryptSession10Container, or the Current User stream says so.</summary>
    public bool IsEncrypted { get; private set; }

    /// <summary>Whether a compound file is a PowerPoint 97-2003 file: it has a "PowerPoint Document" stream.</summary>
    public static bool IsPpt(CompoundFile file) => file.Find("PowerPoint Document") is { Type: CompoundFileEntryType.Stream };

    /// <summary>Reads the file's streams and persist directory, decrypting an encrypted file with <paramref name="password"/>.</summary>
    /// <exception cref="DocumentException">The file is not a PowerPoint 97-2003 file or its records are damaged.</exception>
    /// <exception cref="DocumentPasswordException">The file is encrypted and the password is missing or wrong.</exception>
    public static PptFile Read(CompoundFile file, DocumentLimits limits, string? password = null)
    {
        byte[] stream = file.ReadStream("PowerPoint Document") ?? throw new DocumentException("The compound file has no PowerPoint Document stream: it is not a PowerPoint 97-2003 file.");
        byte[] pictures = file.Find("Pictures") is { Type: CompoundFileEntryType.Stream } entry && entry.Size <= limits.MaxPartSize ? file.ReadStream(entry) : [];
        PptFile ppt = new(file, stream, pictures);
        ppt.ReadEdits(file.ReadStream("Current User"), limits);
        if (ppt.IsEncrypted)
        {
            ppt.Decrypt(password, limits);
        }

        // An encrypted file that leaves its properties in clear (fDocProps) has the plain stream too.
        ppt.Summary ??= file.Find("\u0005SummaryInformation") is { Type: CompoundFileEntryType.Stream } summary && summary.Size <= 1 << 20 ? file.ReadStream(summary) : null;

        ppt.FindDocument();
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
    }

    /// <summary>The DocumentContainer the last user edit names.</summary>
    private void FindDocument()
    {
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

    /// <summary>
    /// Decrypts the file ([MS-PPT] 2.3.7): the CryptSession10Container the user edit names holds the RC4 CryptoAPI
    /// encryption header ([MS-OFFCRYPTO] 2.3.5.1); every other persist object, its record header too, is one RC4 run with the
    /// key of its persist id. The user edits and persist directories are not encrypted.
    /// </summary>
    private void Decrypt(string? password, DocumentLimits limits)
    {
        PptRecord crypt = cryptId > 0 ? Persisted(cryptId) : default;
        if (crypt.Type != PptTypes.CryptSession10Container)
        {
            throw new DocumentException("The PowerPoint 97-2003 presentation says it is encrypted but has no CryptSession10Container: the file is damaged.");
        }

        if (crypt.U16(0) is < 2 or > 4)
        {
            // [MS-PPT] 2.3.7 allows RC4 CryptoAPI only (versions 2.2 to 4.2).
            throw new DocumentException($"The presentation is encrypted with an encryption PowerPoint 97-2003 files do not use (version {crypt.U16(0)}.{crypt.U16(2)}).");
        }

        Func<string, DocEncryption.IDecryptor?> keyFor = DocEncryption.RcKeyMaker(crypt.Bytes, 512, "presentation");
        if (password is null)
        {
            throw new DocumentPasswordException("The presentation is encrypted: give its password in the load options.", wrongPassword: false);
        }

        DocEncryption.IDecryptor decryptor = keyFor(password) ?? throw new DocumentPasswordException("The password of the encrypted presentation is wrong.", wrongPassword: true);
        HashSet<int> done = [crypt.Start];
        long decrypted = 0;
        foreach ((int id, int offset) in persist)
        {
            if (id == cryptId || offset < 0 || offset > Stream.Length - 8 || !done.Add(offset))
            {
                continue;
            }

            DocEncryption.IBlockRun run = decryptor.Run((uint)id)!;
            run.Apply(Stream.AsSpan(offset, 8));
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(Stream.AsSpan(offset + 4));
            if (length > (uint)(Stream.Length - offset - 8))
            {
                // No record: it runs past the stream, so its body is left as it is.
                continue;
            }

            // Persist objects are apart in the stream: all of them together are no longer than it.
            if ((decrypted += length) > Stream.Length)
            {
                throw new DocumentException("The persist objects of the encrypted presentation overlap: the file is damaged.");
            }

            run.Apply(Stream.AsSpan(offset + 8, (int)length));
        }

        Pictures = [.. Pictures];
        PptCrypt.DecryptPictures(Pictures, decryptor);
        Summary = Compound.Find("EncryptedSummary") is { Type: CompoundFileEntryType.Stream } entry && entry.Size <= limits.MaxPartSize
            ? PptCrypt.Summary(Compound.ReadStream(entry), decryptor)
            : null;
    }

    /// <summary>A PersistDirectoryAtom's entries ([MS-PPT] 2.3.4): a 20-bit first id and 12-bit count, then the count's offsets.</summary>
    private void ReadDirectory(int at, DocumentLimits limits)
    {
        PptRecord directory = PptRecord.At(Stream, at, Stream.Length);
        if (directory.Type != PptTypes.PersistDirectoryAtom || !directories.Add(at))
        {
            // Read for a newer user edit already: its entries are all there.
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

                if (++entries > Stream.Length / 4)
                {
                    throw new DocumentException("The persist directories of the presentation overlap: the file is damaged.");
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
