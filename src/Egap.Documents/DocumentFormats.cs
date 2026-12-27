using System.IO.Compression;

using Egap.Documents.Pdf;

namespace Egap.Documents;

/// <summary>Loading and saving without naming the format, and telling formats apart.</summary>
public sealed partial class Document
{
    // Enough for a PDF header after leading bytes (ISO 32000-2 7.5.2 allows them in the first 1024) and a Docling schema name.
    private const int HeadLength = 4096;

    /// <summary>
    /// Reads a file in any format Egap reads, telling them apart by their bytes and, for text, by the file's extension (see
    /// <see cref="Identify(Stream, string?)"/>). DOCX, DOC, RTF, ODT, XSL-FO, PDF, plain text and Docling JSON are built in; HTML, MHTML, EPUB and
    /// Markdown need their add-on package and its <c>Register()</c> call, such as <c>MarkdownFormat.Register()</c>, and XLSX and
    /// CSV need Egap.Spreadsheets and <c>SpreadsheetFormat.Register()</c>. An
    /// encrypted Word file needs its password: see <see cref="Load(string, DocumentLoadOptions?)"/>.
    /// </summary>
    /// <exception cref="DocumentException">The file is not one Egap can read.</exception>
    /// <exception cref="NotSupportedException">The file's format needs a package that is not registered; the message names it.</exception>
    public static Document Load(string path)
    {
        return Load(path, out _);
    }

    /// <summary>Reads a file in any format Egap reads, reporting what could not be read as it was. See <see cref="Load(string)"/>.</summary>
    /// <exception cref="DocumentException">The file is not one Egap can read.</exception>
    /// <exception cref="NotSupportedException">The file's format needs a package that is not registered; the message names it.</exception>
    public static Document Load(string path, out IReadOnlyList<ConversionWarning> warnings)
    {
        return Load(path, out warnings, null);
    }

    /// <summary>
    /// Reads a file in any format Egap reads, with a password for an encrypted file and limits for untrusted ones. See
    /// <see cref="Load(string)"/>.
    /// </summary>
    /// <exception cref="DocumentException">The file is not one Egap can read.</exception>
    /// <exception cref="DocumentPasswordException">The file is encrypted and no password, or no right one, was given.</exception>
    /// <exception cref="NotSupportedException">The file's format needs a package that is not registered; the message names it.</exception>
    public static Document Load(string path, DocumentLoadOptions? options)
    {
        return Load(path, out _, options);
    }

    /// <summary>
    /// Reads a file in any format Egap reads, with a password for an encrypted file and limits for untrusted ones, reporting
    /// what could not be read as it was. See <see cref="Load(string)"/>.
    /// </summary>
    /// <exception cref="DocumentException">The file is not one Egap can read.</exception>
    /// <exception cref="DocumentPasswordException">The file is encrypted and no password, or no right one, was given.</exception>
    /// <exception cref="NotSupportedException">The file's format needs a package that is not registered; the message names it.</exception>
    public static Document Load(string path, out IReadOnlyList<ConversionWarning> warnings, DocumentLoadOptions? options)
    {
        return Load(path, out warnings, options, CancellationToken.None);
    }

    /// <summary>
    /// Reads a file in any format Egap reads, checking <paramref name="cancellationToken"/> as it goes: before each block or
    /// paragraph of a Word, RTF, OpenDocument, HTML, Markdown or e-mail file, and before each page of a PDF. See
    /// <see cref="Load(string)"/>.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="options">A password for an encrypted file and limits for untrusted ones; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The document.</returns>
    /// <exception cref="DocumentException">The file is not one Egap can read.</exception>
    /// <exception cref="DocumentPasswordException">The file is encrypted and no password, or no right one, was given.</exception>
    /// <exception cref="NotSupportedException">The file's format needs a package that is not registered; the message names it.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static Document Load(string path, DocumentLoadOptions? options, CancellationToken cancellationToken)
    {
        return Load(path, out _, options, cancellationToken);
    }

    /// <summary>
    /// Reads a file in any format Egap reads, reporting what could not be read as it was and checking
    /// <paramref name="cancellationToken"/> as it goes. See <see cref="Load(string, DocumentLoadOptions?, CancellationToken)"/>.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="warnings">What could not be read as it was.</param>
    /// <param name="options">A password for an encrypted file and limits for untrusted ones; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The document.</returns>
    /// <exception cref="DocumentException">The file is not one Egap can read.</exception>
    /// <exception cref="DocumentPasswordException">The file is encrypted and no password, or no right one, was given.</exception>
    /// <exception cref="NotSupportedException">The file's format needs a package that is not registered; the message names it.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static Document Load(string path, out IReadOnlyList<ConversionWarning> warnings, DocumentLoadOptions? options, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        cancellationToken.ThrowIfCancellationRequested();
        byte[] bytes = File.ReadAllBytes(path);
        Document document = Load(bytes, Path.GetExtension(path), out warnings, WithCancellation(options, cancellationToken), Path.GetDirectoryName(Path.GetFullPath(path)));
        document.FileName = path;
        return document;
    }

    /// <summary>
    /// Reads a file in any format Egap reads, its bytes read asynchronously and then parsed on the calling thread, checking
    /// <paramref name="cancellationToken"/> as it goes. See <see cref="Load(string, DocumentLoadOptions?, CancellationToken)"/>.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="options">A password for an encrypted file and limits for untrusted ones; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The document.</returns>
    /// <exception cref="DocumentException">The file is not one Egap can read.</exception>
    /// <exception cref="DocumentPasswordException">The file is encrypted and no password, or no right one, was given.</exception>
    /// <exception cref="NotSupportedException">The file's format needs a package that is not registered; the message names it.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static async Task<Document> LoadAsync(string path, DocumentLoadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        cancellationToken.ThrowIfCancellationRequested();
        byte[] bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        Document document = Load(bytes, Path.GetExtension(path), out _, WithCancellation(options, cancellationToken), Path.GetDirectoryName(Path.GetFullPath(path)));
        document.FileName = path;
        return document;
    }

    /// <summary>
    /// Reads a file in any format Egap reads from a stream, which is left open: the stream is read asynchronously and then
    /// parsed on the calling thread, checking <paramref name="cancellationToken"/> as it goes. See
    /// <see cref="Load(string, DocumentLoadOptions?, CancellationToken)"/>.
    /// </summary>
    /// <param name="stream">The file.</param>
    /// <param name="options">A password for an encrypted file and limits for untrusted ones; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The document.</returns>
    /// <exception cref="DocumentException">The stream is not a file Egap can read.</exception>
    /// <exception cref="DocumentPasswordException">The file is encrypted and no password, or no right one, was given.</exception>
    /// <exception cref="NotSupportedException">The file's format needs a package that is not registered; the message names it.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static async Task<Document> LoadAsync(Stream stream, DocumentLoadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        cancellationToken.ThrowIfCancellationRequested();
        using MemoryStream copy = new();
        await stream.CopyToAsync(copy, cancellationToken).ConfigureAwait(false);
        return Load(copy.ToArray(), null, out _, WithCancellation(options, cancellationToken));
    }

    /// <summary>Reads a file in any format Egap reads from a stream, which is left open. See <see cref="Load(string)"/>.</summary>
    /// <exception cref="DocumentException">The stream is not a file Egap can read.</exception>
    /// <exception cref="NotSupportedException">The file's format needs a package that is not registered; the message names it.</exception>
    public static Document Load(Stream stream)
    {
        return Load(stream, out _);
    }

    /// <summary>
    /// Reads a file in any format Egap reads from a stream, which is left open, reporting what could not be read as it was.
    /// See <see cref="Load(string)"/>.
    /// </summary>
    /// <exception cref="DocumentException">The stream is not a file Egap can read.</exception>
    /// <exception cref="NotSupportedException">The file's format needs a package that is not registered; the message names it.</exception>
    public static Document Load(Stream stream, out IReadOnlyList<ConversionWarning> warnings)
    {
        return Load(stream, out warnings, null);
    }

    /// <summary>
    /// Reads a file in any format Egap reads from a stream, which is left open, with a password for an encrypted file and
    /// limits for untrusted ones. See <see cref="Load(string)"/>.
    /// </summary>
    /// <exception cref="DocumentException">The stream is not a file Egap can read.</exception>
    /// <exception cref="DocumentPasswordException">The file is encrypted and no password, or no right one, was given.</exception>
    /// <exception cref="NotSupportedException">The file's format needs a package that is not registered; the message names it.</exception>
    public static Document Load(Stream stream, DocumentLoadOptions? options)
    {
        return Load(stream, out _, options);
    }

    /// <summary>
    /// Reads a file in any format Egap reads from a stream, which is left open, with a password for an encrypted file and
    /// limits for untrusted ones, reporting what could not be read as it was. See <see cref="Load(string)"/>.
    /// </summary>
    /// <exception cref="DocumentException">The stream is not a file Egap can read.</exception>
    /// <exception cref="DocumentPasswordException">The file is encrypted and no password, or no right one, was given.</exception>
    /// <exception cref="NotSupportedException">The file's format needs a package that is not registered; the message names it.</exception>
    public static Document Load(Stream stream, out IReadOnlyList<ConversionWarning> warnings, DocumentLoadOptions? options)
    {
        return Load(stream, out warnings, options, CancellationToken.None);
    }

    /// <summary>
    /// Reads a file in any format Egap reads from a stream, which is left open, checking <paramref name="cancellationToken"/>
    /// as it goes. See <see cref="Load(string, DocumentLoadOptions?, CancellationToken)"/>.
    /// </summary>
    /// <param name="stream">The file.</param>
    /// <param name="options">A password for an encrypted file and limits for untrusted ones; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The document.</returns>
    /// <exception cref="DocumentException">The stream is not a file Egap can read.</exception>
    /// <exception cref="DocumentPasswordException">The file is encrypted and no password, or no right one, was given.</exception>
    /// <exception cref="NotSupportedException">The file's format needs a package that is not registered; the message names it.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static Document Load(Stream stream, DocumentLoadOptions? options, CancellationToken cancellationToken)
    {
        return Load(stream, out _, options, cancellationToken);
    }

    /// <summary>
    /// Reads a file in any format Egap reads from a stream, which is left open, reporting what could not be read as it was and
    /// checking <paramref name="cancellationToken"/> as it goes. See <see cref="Load(string, DocumentLoadOptions?, CancellationToken)"/>.
    /// </summary>
    /// <param name="stream">The file.</param>
    /// <param name="warnings">What could not be read as it was.</param>
    /// <param name="options">A password for an encrypted file and limits for untrusted ones; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The document.</returns>
    /// <exception cref="DocumentException">The stream is not a file Egap can read.</exception>
    /// <exception cref="DocumentPasswordException">The file is encrypted and no password, or no right one, was given.</exception>
    /// <exception cref="NotSupportedException">The file's format needs a package that is not registered; the message names it.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static Document Load(Stream stream, out IReadOnlyList<ConversionWarning> warnings, DocumentLoadOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        cancellationToken.ThrowIfCancellationRequested();
        using MemoryStream copy = new();
        stream.CopyTo(copy);
        return Load(copy.ToArray(), null, out warnings, WithCancellation(options, cancellationToken));
    }

    /// <summary>
    /// The options with <paramref name="cancellationToken"/> in their limits, which every reader is handed; the options as
    /// they are when the token cannot be cancelled.
    /// </summary>
    private static DocumentLoadOptions? WithCancellation(DocumentLoadOptions? options, CancellationToken cancellationToken) =>
        !cancellationToken.CanBeCanceled ? options : new DocumentLoadOptions
        {
            Password = options?.Password,
            PasswordCallback = options?.PasswordCallback,
            Limits = (options?.Limits ?? new DocumentLimits()).WithCancellation(cancellationToken),
        };

    /// <summary>
    /// Saves the document in the format its file extension names: .docx, .dotx, .docm and .dotm as Word's, .pdf as PDF (as
    /// <see cref="PdfExport.SaveAsPdf(Document, string, PdfExportOptions?)"/> writes it), .rtf as RTF, .odt, .ott, .fodt and
    /// .fott as OpenDocument Text (ODF 1.3), .txt as plain text, and, once their add-on is registered, .html and .htm as HTML,
    /// .mht and .mhtml as MHTML, .epub as EPUB and .md and .markdown as Markdown.
    /// </summary>
    /// <returns>What the format could not hold.</returns>
    /// <exception cref="ArgumentException">The extension names no format Egap.Documents writes.</exception>
    /// <exception cref="NotSupportedException">The format needs a package that is not registered; the message names it.</exception>
    public IReadOnlyList<ConversionWarning> Save(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        DocumentFormatKind kind = KindOfExtension(Path.GetExtension(path));
        if (kind == DocumentFormatKind.Unknown)
        {
            throw new ArgumentException($"No format writes the extension \"{Path.GetExtension(path)}\".", nameof(path));
        }

        return DocumentFormatRegistry.WriterFor(kind)(this, path);
    }

    /// <summary>
    /// Tells which format a file is in without loading it, from its first bytes and, for text, its extension: a ZIP package
    /// whose first entry is an EPUB <c>mimetype</c> is EPUB, one with a part under <c>xl/</c> or named .xlsx, .xlsm, .xltx,
    /// .xltm or .xlsb is an Excel workbook, another ZIP package is Word's, a compound file with a <c>WordDocument</c> stream is a
    /// binary Word file (DOC), one with an Outlook properties stream is an MSG file, a compound file that holds an encrypted package is Word's, or an Excel workbook when its name
    /// says so, and another compound file is taken as Word's, an OpenDocument text package is ODT, a MIME
    /// message of <c>multipart/related</c> parts is MHTML, <c>%PDF-</c> is PDF, <c>{\rtf</c> is RTF, a JSON object naming the <c>DoclingDocument</c> schema is
    /// Docling JSON, text that starts with a tag is HTML, and other text is Markdown, or plain text when the extension says
    /// so. It needs no add-on package, so a program can tell its user which package a file needs. An encrypted file is
    /// identified as its format; <see cref="IsEncrypted(Stream, string?)"/> tells whether it needs a password.
    /// </summary>
    /// <param name="stream">The file. A stream that can seek is put back where it was; one that cannot has its first bytes read.</param>
    /// <param name="fileName">The file's name or extension, or <see langword="null"/> to go by the bytes alone.</param>
    /// <returns>The format, or <see cref="DocumentFormatKind.Unknown"/> for binary data no format here knows.</returns>
    public static DocumentFormatKind Identify(Stream stream, string? fileName = null) => Identify(stream, fileName, out _);

    /// <summary>
    /// Whether a file needs a password to load, without loading it: an encrypted Office package (DOCX, XLSX or PPTX), a
    /// password-protected binary Word file (DOC) or a password-protected OpenDocument text package. Loading one needs its
    /// password, in <see cref="DocumentLoadOptions.Password"/>, <see cref="DocxLoadOptions.Password"/> or
    /// <see cref="OdtLoadOptions.Password"/>; <see cref="Identify(Stream, string?)"/> tells which format it is.
    /// </summary>
    /// <param name="stream">The file. A stream that can seek is put back where it was; one that cannot has its first bytes read.</param>
    /// <param name="fileName">The file's name or extension, or <see langword="null"/> to go by the bytes alone.</param>
    /// <returns>Whether the file is encrypted or password-protected.</returns>
    public static bool IsEncrypted(Stream stream, string? fileName = null)
    {
        Identify(stream, fileName, out bool encrypted);
        return encrypted;
    }

    /// <summary>Whether the file at <paramref name="path"/> needs a password to load. See <see cref="IsEncrypted(Stream, string?)"/>.</summary>
    /// <returns>Whether the file is encrypted or password-protected.</returns>
    public static bool IsEncrypted(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        using FileStream stream = File.OpenRead(path);
        return IsEncrypted(stream, path);
    }

    // Whether the bytes are a MacBinary or AppleSingle file whose data fork is a compound file; the fork may start past the head.
    private static bool IsWrappedCompound(Stream stream, long start, ReadOnlySpan<byte> head)
    {
        long offset = MacWord.MacWordContainer.ForkOffset(head);
        if (offset < 0)
        {
            return false;
        }

        Span<byte> magic = stackalloc byte[4];
        if (offset + 4 <= head.Length)
        {
            head.Slice((int)offset, 4).CopyTo(magic);
        }
        else
        {
            if (start + offset + 4 > stream.Length)
            {
                return false;
            }

            stream.Position = start + offset;
            stream.ReadExactly(magic);
            stream.Position = start;
        }

        return magic is [0xD0, 0xCF, 0x11, 0xE0];
    }

    private static DocumentFormatKind Identify(Stream stream, string? fileName, out bool encrypted)
    {
        ArgumentNullException.ThrowIfNull(stream);
        encrypted = false;
        byte[] head = new byte[HeadLength];
        long start = stream.CanSeek ? stream.Position : 0;
        int length = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        if (stream.CanSeek)
        {
            stream.Position = start;
        }

        string? extension = fileName is null ? null : Path.GetExtension(fileName) is { Length: > 0 } e ? e : fileName;
        DocumentFormatKind kind = Identify(head.AsSpan(0, length), extension);

        // A compound file in a MacBinary or AppleSingle wrapper (Word 6 and Word 98 for the Macintosh) is judged by the file inside.
        if (stream.CanSeek && IsWrappedCompound(stream, start, head.AsSpan(0, length)))
        {
            byte[] whole = new byte[stream.Length - start];
            stream.ReadExactly(whole);
            stream.Position = start;
            byte[] inner = MacWord.MacWordContainer.UnwrapCompound(whole);
            return CompoundKind(new MemoryStream(inner, writable: false), extension, out _, out encrypted);
        }

        // A compound file is encrypted when its directory names the encrypted package, and a binary Word file when it has a
        // WordDocument stream; a stream that cannot seek is judged by the sectors among its first bytes.
        if (kind == DocumentFormatKind.Docx && Office.CompoundFile.IsCompoundFile(head.AsSpan(0, length)))
        {
            kind = CompoundKind(stream.CanSeek ? stream : new MemoryStream(head, 0, length, writable: false), extension, out _, out encrypted);
        }

        // ZIP positions are the file's, so the package's directory can only be read from a stream that starts at its file.
        if (stream.CanSeek && start == 0 && IsUnplacedZip(head.AsSpan(0, length), kind))
        {
            kind = ZipKind(stream);
        }

        // An encrypted OpenDocument package says so in its manifest, which a stream that cannot seek may hold too late to read.
        if (kind is DocumentFormatKind.Odt or DocumentFormatKind.Odp && stream.CanSeek && head is [0x50, 0x4B, 0x03, 0x04, ..] && Odf.OdfPackage.IsEncryptedZip(stream))
        {
            encrypted = true;
        }

        if (stream.CanSeek)
        {
            stream.Position = start;
        }

        return kind;
    }

    /// <summary>Tells which format the file at <paramref name="path"/> is in without loading it. See <see cref="Identify(Stream, string?)"/>.</summary>
    /// <returns>The format, or <see cref="DocumentFormatKind.Unknown"/> for binary data no format here knows.</returns>
    public static DocumentFormatKind Identify(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        using FileStream stream = File.OpenRead(path);
        return Identify(stream, path);
    }

    /// <summary>
    /// Which file a compound file is: a binary Word file (DOC), a PowerPoint 97-2003 deck (PPT), an Outlook item (MSG), an encrypted package (an
    /// Excel workbook or PowerPoint deck when its name says so, else Word's), or else DOCX, whose reader names it.
    /// </summary>
    private static DocumentFormatKind CompoundKind(Stream source, string? extension, out bool binaryWord, out bool encrypted)
    {
        long start = source.Position;
        binaryWord = false;
        encrypted = false;
        try
        {
            Office.CompoundFile file = Office.CompoundFile.Read(source, new DocumentLimits());
            if (Office.OfficeEncryption.IsEncryptedPackage(file))
            {
                encrypted = true;
                return KindOfExtension(extension) is DocumentFormatKind.Xlsx or DocumentFormatKind.Pptx ? KindOfExtension(extension) : DocumentFormatKind.Docx;
            }

            if (Doc.DocReader.IsWordDocument(file, out bool passwordProtected))
            {
                binaryWord = true;
                encrypted = passwordProtected;
                return DocumentFormatKind.Doc;
            }

            // An Outlook item ([MS-OXMSG] 2.4): its properties stream at the root.
            if (file.Find("__properties_version1.0") is { Type: Office.CompoundFileEntryType.Stream })
            {
                return DocumentFormatKind.Msg;
            }

            if (file.Find("PowerPoint Document") is { Type: Office.CompoundFileEntryType.Stream })
            {
                // [MS-PPT] 2.3.7: an encrypted deck keeps its summary in "EncryptedSummary", and its Current User stream says so.
                encrypted = file.Find("EncryptedSummary") is { Type: Office.CompoundFileEntryType.Stream } || PptTokenSaysEncrypted(file);
                return DocumentFormatKind.Ppt;
            }

            return DocumentFormatKind.Docx;
        }
        catch (Exception e) when (e is DocumentException or IOException or ArgumentException or InvalidOperationException)
        {
            return DocumentFormatKind.Docx;
        }
        finally
        {
            source.Position = start;
        }
    }

    /// <summary>Whether a PowerPoint 97-2003 file's CurrentUserAtom has the encrypted header token ([MS-PPT] 2.3.2).</summary>
    private static bool PptTokenSaysEncrypted(Office.CompoundFile file)
    {
        if (file.Find("Current User") is not { Type: Office.CompoundFileEntryType.Stream, Size: >= 16 and <= 4096 } entry)
        {
            return false;
        }

        byte[] currentUser = file.ReadStream(entry);
        return currentUser.Length >= 16 && System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(currentUser.AsSpan(12)) == 0xF3D1C4DF;
    }

    internal static Document Load(byte[] bytes, string? extension, out IReadOnlyList<ConversionWarning> warnings, DocumentLoadOptions? options, string? folder = null)
    {
        Document document = Read(bytes, extension, out warnings, options, out DocumentFormatKind kind, folder);
        document.SourceFormat = kind;
        return document;
    }

    private static Document Read(byte[] bytes, string? extension, out IReadOnlyList<ConversionWarning> warnings, DocumentLoadOptions? options, out DocumentFormatKind kind, string? folder = null)
    {
        // A Word 6 or Word 98 file for the Macintosh comes wrapped in MacBinary or AppleSingle; its data fork is the compound file.
        bytes = MacWord.MacWordContainer.UnwrapCompound(bytes);
        kind = Identify(bytes.AsSpan(0, Math.Min(bytes.Length, HeadLength)), extension);
        if (IsUnplacedZip(bytes.AsSpan(0, Math.Min(bytes.Length, HeadLength)), kind))
        {
            kind = ZipKind(new MemoryStream(bytes, writable: false));
        }

        if (kind == DocumentFormatKind.Unknown)
        {
            throw new DocumentException("The file is not one Egap can read.");
        }

        // XSL-FO takes the limits; a file's graphics come from its own folder and nothing outside it.
        if (kind == DocumentFormatKind.XslFo)
        {
            XslFoLoadOptions foOptions = folder is null ? new XslFoLoadOptions { Limits = options?.Limits ?? new DocumentLimits() } : XslFoLoadOptions.InFolder(folder, options?.Limits);
            return XslFoFormat.Read(bytes, out warnings, foOptions);
        }

        // A binary Word file, password-protected or not, takes the options' password and limits.
        if (kind == DocumentFormatKind.Docx && Office.CompoundFile.IsCompoundFile(bytes))
        {
            DocumentFormatKind compound = CompoundKind(new MemoryStream(bytes, writable: false), extension, out bool binaryWord, out _);
            if (binaryWord)
            {
                kind = DocumentFormatKind.Doc;
                options ??= new DocumentLoadOptions();
                return Doc.DocReader.Read(bytes, options.Limits, options.Password, options.PasswordCallback, out warnings);
            }

            // An encrypted workbook or deck, or a binary deck, goes to its package's reader, which takes the password.
            if (compound is DocumentFormatKind.Xlsx or DocumentFormatKind.Pptx or DocumentFormatKind.Ppt or DocumentFormatKind.Msg)
            {
                kind = compound;
                if (options is not null && DocumentFormatRegistry.OptionsReaderFor(kind) is { } encrypted)
                {
                    return encrypted(bytes, options, out warnings);
                }

                return DocumentFormatRegistry.ReaderFor(kind)(bytes, out warnings);
            }
        }

        // DOCX, encrypted packages included, and RTF take the options' password and limits.
        if (kind == DocumentFormatKind.Docx && options is not null)
        {
            using MemoryStream stream = new(bytes, writable: false);
            return DocxFormat.Load(stream, out warnings, new DocxLoadOptions
            {
                Limits = options.Limits,
                Password = options.Password,
                PasswordCallback = options.PasswordCallback,
            });
        }

        if (kind == DocumentFormatKind.Rtf && options is not null)
        {
            return RtfFormat.Read(bytes, out warnings, new RtfLoadOptions { Limits = options.Limits });
        }

        if (kind == DocumentFormatKind.Odt && options is not null)
        {
            return OdtFormat.Read(bytes, out warnings, new OdtLoadOptions
            {
                Limits = options.Limits,
                Password = options.Password,
                PasswordCallback = options.PasswordCallback,
            });
        }

        // Separated text is read by its name too: a .tsv or .tab file is split at tabs.
        if (kind == DocumentFormatKind.Csv && extension is not null && DocumentFormatRegistry.OptionsReaderFor(kind) is { } named)
        {
            return named(bytes, new DocumentLoadOptions { Extension = extension, Limits = options?.Limits ?? new DocumentLimits() }, out warnings);
        }

        if (options is not null && DocumentFormatRegistry.OptionsReaderFor(kind) is { } withOptions)
        {
            return withOptions(bytes, options, out warnings);
        }

        return DocumentFormatRegistry.ReaderFor(kind)(bytes, out warnings);
    }

    private static DocumentFormatKind Identify(ReadOnlySpan<byte> head, string? extension)
    {
        // An EPUB's first entry is its stored mimetype (EPUB 3.3 OCF 4.3): the name at offset 30, the type right after it.
        if (head is [0x50, 0x4B, 0x03, 0x04, ..] && head.Length >= 58 && head[30..38].SequenceEqual("mimetype"u8)
            && head[38..58].SequenceEqual("application/epub+zip"u8))
        {
            return DocumentFormatKind.Epub;
        }

        // An OpenDocument package's first entry is its stored mimetype too (ODF 1.3 Part 2, 3.3); a ZIP package named .odt,
        // .ott or .fodt is taken as one when a writer put the mimetype elsewhere.
        if (Odf.OdfNames.IsText(Odf.OdfPackage.MediaTypeOfZip(head))
            || (head is [0x50, 0x4B, 0x03, 0x04, ..] && KindOfExtension(extension) == DocumentFormatKind.Odt))
        {
            return DocumentFormatKind.Odt;
        }

        // An OpenDocument presentation names its type the same way.
        if (Odf.OdfNames.IsPresentation(Odf.OdfPackage.MediaTypeOfZip(head))
            || (head is [0x50, 0x4B, 0x03, 0x04, ..] && KindOfExtension(extension) == DocumentFormatKind.Odp))
        {
            return DocumentFormatKind.Odp;
        }

        // A ZIP package with a part under xl/, or one named as a workbook, is Excel's.
        if (head is [0x50, 0x4B, 0x03, 0x04, ..] && (HasPart(head, "xl/"u8) || KindOfExtension(extension) == DocumentFormatKind.Xlsx))
        {
            return DocumentFormatKind.Xlsx;
        }

        // A ZIP package with a part under ppt/, or one named as a deck, is PowerPoint's.
        if (head is [0x50, 0x4B, 0x03, 0x04, ..] && (HasPart(head, "ppt/"u8) || KindOfExtension(extension) == DocumentFormatKind.Pptx))
        {
            return DocumentFormatKind.Pptx;
        }

        // Another ZIP package, or an old compound file (whose error names it), is Word's.
        if (head is [0x50, 0x4B, 0x03, 0x04, ..] or [0xD0, 0xCF, 0x11, 0xE0, ..])
        {
            return DocumentFormatKind.Docx;
        }

        // A Word 4 or 5 document for the Macintosh: its data fork, bare or in MacBinary, AppleSingle or AppleDouble, whatever the
        // file is named.
        if (MacWord.MacWordContainer.IsMacWord(head))
        {
            return DocumentFormatKind.MacWord;
        }

        if (head[..Math.Min(head.Length, 1024)].IndexOf("%PDF-"u8) >= 0)
        {
            return DocumentFormatKind.Pdf;
        }

        if (IsRtf(head))
        {
            return DocumentFormatKind.Rtf;
        }

        if (XslFo.FoTreeReader.Sniff(head))
        {
            return DocumentFormatKind.XslFo;
        }

        DocumentFormatKind named = KindOfExtension(extension);
        if (named is DocumentFormatKind.Html or DocumentFormatKind.Markdown or DocumentFormatKind.Text or DocumentFormatKind.Mhtml or DocumentFormatKind.Csv
            or DocumentFormatKind.Eml or DocumentFormatKind.XslFo)
        {
            return named;
        }

        // A mail message names who wrote it and who or when; a web archive's From names its saver ("<Saved by Blink>"), if
        // anything. Apple Mail's EMLX puts the message's length on a line before it.
        bool cut = head.Length >= HeadLength;
        if (IsMailMessage(head, cut) || (SkipEmlxLength(head) is { } emlx && IsMailMessage(emlx, cut)))
        {
            return DocumentFormatKind.Eml;
        }

        if (IsMultipartRelated(head))
        {
            return DocumentFormatKind.Mhtml;
        }

        if (IsDoclingJson(head))
        {
            return DocumentFormatKind.DoclingJson;
        }

        if (Odf.OdfPackage.IsFlatText(head))
        {
            return DocumentFormatKind.Odt;
        }

        if (Odf.OdfPackage.IsFlatPresentation(head))
        {
            return DocumentFormatKind.Odp;
        }

        if (StartsWithMarkup(head))
        {
            return DocumentFormatKind.Html;
        }

        // Binary data: a NUL byte, which UTF-8 text does not hold.
        return head.Contains((byte)0) ? DocumentFormatKind.Unknown : DocumentFormatKind.Markdown;
    }

    private static DocumentFormatKind KindOfExtension(string? extension) => extension?.ToUpperInvariant() switch
    {
        ".DOCX" or ".DOTX" or ".DOCM" or ".DOTM" => DocumentFormatKind.Docx,
        ".HTML" or ".HTM" or ".XHTML" => DocumentFormatKind.Html,
        ".MD" or ".MARKDOWN" or ".MDOWN" or ".MKD" => DocumentFormatKind.Markdown,
        ".TXT" or ".TEXT" => DocumentFormatKind.Text,
        ".PDF" => DocumentFormatKind.Pdf,
        ".JSON" => DocumentFormatKind.DoclingJson,
        ".EPUB" => DocumentFormatKind.Epub,
        ".MHT" or ".MHTML" => DocumentFormatKind.Mhtml,
        ".EML" or ".EMLX" => DocumentFormatKind.Eml,
        ".MSG" => DocumentFormatKind.Msg,
        ".RTF" => DocumentFormatKind.Rtf,
        ".FO" or ".XSLFO" or ".FOB" => DocumentFormatKind.XslFo,
        ".DOC" or ".DOT" => DocumentFormatKind.Doc,
        ".ODT" or ".OTT" or ".FODT" or ".FOTT" => DocumentFormatKind.Odt,
        ".XLSX" or ".XLSM" or ".XLTX" or ".XLTM" or ".XLSB" => DocumentFormatKind.Xlsx,
        ".CSV" or ".TSV" or ".TAB" => DocumentFormatKind.Csv,
        ".PPTX" or ".PPTM" or ".PPSX" or ".PPSM" or ".POTX" or ".POTM" => DocumentFormatKind.Pptx,
        ".ODP" or ".OTP" or ".FODP" => DocumentFormatKind.Odp,
        ".PPT" or ".PPS" or ".POT" => DocumentFormatKind.Ppt,
        _ => DocumentFormatKind.Unknown,
    };

    /// <summary>
    /// Whether a ZIP file's local headers among its first bytes name a part under <paramref name="prefix"/>: <c>xl/</c>, as
    /// every SpreadsheetML package has (ECMA-376 Part 1, 12.3), or <c>ppt/</c>, as every PresentationML package has (13.3).
    /// The walk stops at an entry whose size its header does not give.
    /// </summary>
    private static bool HasPart(ReadOnlySpan<byte> head, ReadOnlySpan<byte> prefix)
    {
        int at = 0;
        while (at + 30 <= head.Length && head[at..] is [0x50, 0x4B, 0x03, 0x04, ..])
        {
            int flags = head[at + 6] | (head[at + 7] << 8);
            long size = (uint)(head[at + 18] | (head[at + 19] << 8) | (head[at + 20] << 16) | (head[at + 21] << 24));
            int nameLength = head[at + 26] | (head[at + 27] << 8);
            int extra = head[at + 28] | (head[at + 29] << 8);
            if (at + 30 + nameLength > head.Length)
            {
                return false;
            }

            if (head.Slice(at + 30, nameLength).StartsWith(prefix))
            {
                return true;
            }

            if ((flags & 8) != 0)
            {
                return false;
            }

            long next = at + 30L + nameLength + extra + size;
            if (next >= head.Length)
            {
                return false;
            }

            at = (int)next;
        }

        return false;
    }

    /// <summary>
    /// Whether a ZIP package was taken for Word's only because its first bytes name no part under <c>word/</c>: the walk of
    /// local headers stops at an entry written with a data descriptor, and a first part can be longer than the bytes read.
    /// </summary>
    private static bool IsUnplacedZip(ReadOnlySpan<byte> head, DocumentFormatKind kind) =>
        kind == DocumentFormatKind.Docx && head is [0x50, 0x4B, 0x03, 0x04, ..] && !HasPart(head, "word/"u8);

    /// <summary>What the parts a ZIP package's central directory names say it is: Word's unless they are Excel's or PowerPoint's.</summary>
    private static DocumentFormatKind ZipKind(Stream stream)
    {
        DocumentFormatKind kind = DocumentFormatKind.Docx;
        try
        {
            using ZipArchive archive = new(stream, ZipArchiveMode.Read, leaveOpen: true);
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                if (entry.FullName.StartsWith("word/", StringComparison.Ordinal))
                {
                    return DocumentFormatKind.Docx;
                }

                if (entry.FullName.StartsWith("xl/", StringComparison.Ordinal))
                {
                    kind = DocumentFormatKind.Xlsx;
                }
                else if (kind == DocumentFormatKind.Docx && entry.FullName.StartsWith("ppt/", StringComparison.Ordinal))
                {
                    kind = DocumentFormatKind.Pptx;
                }
            }
        }
        catch (InvalidDataException)
        {
            // Not a readable package: the Word reader says what is wrong with it.
        }

        return kind;
    }

    /// <summary>Whether the bytes start with <c>{\rtf</c>, after a byte order mark or white space as Word allows.</summary>
    private static bool IsRtf(ReadOnlySpan<byte> bytes)
    {
        if (bytes is [0xEF, 0xBB, 0xBF, ..])
        {
            bytes = bytes[3..];
        }

        return bytes.TrimStart(" \t\r\n"u8).StartsWith("{\\rtf"u8);
    }

    /// <summary>Whether the text is a JSON object whose <c>schema_name</c> is Docling's, as Docling writes it.</summary>
    private static bool IsDoclingJson(ReadOnlySpan<byte> bytes)
    {
        if (bytes is [0xEF, 0xBB, 0xBF, ..])
        {
            bytes = bytes[3..];
        }

        if (bytes.TrimStart(" \t\r\n"u8) is not [(byte)'{', ..])
        {
            return false;
        }

        int name = bytes.IndexOf("\"schema_name\""u8);
        return name >= 0 && bytes[(name + "\"schema_name\"".Length)..].TrimStart(" \t\r\n:"u8).StartsWith("\"DoclingDocument\""u8);
    }

    /// <summary>
    /// Whether the bytes start with an e-mail message's header (RFC 5322): only header lines, a From field naming a person
    /// rather than a web archive's saver, and a To, Cc, Date, Message-ID, Received or Return-Path field. When the header
    /// runs on past the bytes (<paramref name="cut"/>), as delivery and signature fields can make it, a Received or
    /// Return-Path field is enough, for From may come later.
    /// </summary>
    private static bool IsMailMessage(ReadOnlySpan<byte> bytes, bool cut)
    {
        cut = cut && bytes.IndexOf("\r\n\r\n"u8) < 0 && bytes.IndexOf("\n\n"u8) < 0;
        if (cut)
        {
            // The last line is only partly here.
            bytes = bytes[..(bytes.LastIndexOf((byte)'\n') + 1)];
        }

        if (!OnlyHeaders(bytes, out ReadOnlySpan<byte> headers))
        {
            return false;
        }

        bool from = false, other = false, delivered = false;
        foreach (Range range in headers.Split((byte)'\n'))
        {
            ReadOnlySpan<byte> line = headers[range].TrimEnd((byte)'\r');
            if (line.IsEmpty || line[0] is (byte)' ' or (byte)'\t')
            {
                continue;
            }

            int colon = line.IndexOf((byte)':');
            ReadOnlySpan<byte> name = line[..colon];
            if (IndexOfIgnoreCase(name, "from"u8) == 0 && name.Length == 4)
            {
                from = IndexOfIgnoreCase(line[(colon + 1)..], "saved by"u8) < 0;
            }
            else if (name.Length is >= 2 and <= 11 && (Is(name, "to"u8) || Is(name, "cc"u8) || Is(name, "date"u8) || Is(name, "message-id"u8)
                || Is(name, "received"u8) || Is(name, "return-path"u8)))
            {
                other = true;
                delivered |= Is(name, "received"u8) || Is(name, "return-path"u8);
            }
            else if (Is(name, "snapshot-content-location"u8))
            {
                return false;
            }
        }

        return (from && other) || (cut && delivered);

        static bool Is(ReadOnlySpan<byte> name, ReadOnlySpan<byte> lower) => name.Length == lower.Length && IndexOfIgnoreCase(name, lower) == 0;
    }

    /// <summary>The bytes after an EMLX file's first line, the message's length in digits; null when they do not start so.</summary>
    private static ReadOnlySpan<byte> SkipEmlxLength(ReadOnlySpan<byte> bytes)
    {
        int i = 0;
        while (i < bytes.Length && i < 16 && bytes[i] is (>= (byte)'0' and <= (byte)'9') or (byte)' ')
        {
            i++;
        }

        if (i == 0 || i >= bytes.Length || bytes[..i].Trim((byte)' ').IsEmpty)
        {
            return null;
        }

        if (bytes[i] == (byte)'\r')
        {
            i++;
        }

        return i < bytes.Length && bytes[i] == (byte)'\n' ? bytes[(i + 1)..] : null;
    }

    /// <summary>Whether the bytes start with header lines only (a name and a colon, or a folded continuation) up to a blank line.</summary>
    private static bool OnlyHeaders(ReadOnlySpan<byte> bytes, out ReadOnlySpan<byte> headers)
    {
        int end = bytes.IndexOf("\r\n\r\n"u8) is >= 0 and var crlf ? crlf : bytes.IndexOf("\n\n"u8);
        headers = end >= 0 ? bytes[..end] : bytes;
        if (headers.IsEmpty || !char.IsAsciiLetter((char)headers[0]))
        {
            return false;
        }

        foreach (Range range in headers.Split((byte)'\n'))
        {
            ReadOnlySpan<byte> line = headers[range].TrimEnd((byte)'\r');
            if (line.IsEmpty || line[0] is (byte)' ' or (byte)'\t')
            {
                continue;
            }

            int colon = line.IndexOf((byte)':');
            if (colon <= 0 || line[..colon].ContainsAny(" \t"u8))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether the bytes start with MIME headers (RFC 5322 header lines up to the first empty line) whose Content-Type is
    /// multipart/related, as Chromium's and Word's web archives do.
    /// </summary>
    private static bool IsMultipartRelated(ReadOnlySpan<byte> bytes)
    {
        if (!OnlyHeaders(bytes, out ReadOnlySpan<byte> headers))
        {
            return false;
        }

        int type = IndexOfIgnoreCase(headers, "content-type:"u8);
        return type >= 0 && IndexOfIgnoreCase(headers[type..], "multipart/related"u8) >= 0;
    }

    private static int IndexOfIgnoreCase(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> lower)
    {
        for (int i = 0; i + lower.Length <= bytes.Length; i++)
        {
            int j = 0;
            while (j < lower.Length && (bytes[i + j] | 0x20) == lower[j])
            {
                j++;
            }

            if (j == lower.Length)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Whether the text starts, past a byte order mark and white space, with a tag, a doctype or a comment.</summary>
    private static bool StartsWithMarkup(ReadOnlySpan<byte> bytes)
    {
        if (bytes is [0xEF, 0xBB, 0xBF, ..])
        {
            bytes = bytes[3..];
        }
        else if (bytes is [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..])
        {
            // UTF-16 text: only HTML is read in it.
            return true;
        }

        int i = 0;
        while (i < bytes.Length && bytes[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
        {
            i++;
        }

        return i + 1 < bytes.Length && bytes[i] == (byte)'<' && (bytes[i + 1] is (byte)'!' or (byte)'?' || char.IsAsciiLetter((char)bytes[i + 1]));
    }
}
