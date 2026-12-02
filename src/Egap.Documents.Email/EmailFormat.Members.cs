namespace Egap.Documents;

public static partial class EmailFormat
{
    extension(Document)
    {
        /// <summary>Reads an EML or EMLX file as a document, as <see cref="Load(string, EmailLoadOptions?)"/> does.</summary>
        public static Document LoadEml(string path, EmailLoadOptions? options = null) => Load(path, options);

        /// <summary>
        /// Reads an EML or EMLX file as a document, reporting what the body could only approximate or left out, as
        /// <see cref="Load(string, out IReadOnlyList{ConversionWarning}, EmailLoadOptions?)"/> does.
        /// </summary>
        public static Document LoadEml(string path, out IReadOnlyList<ConversionWarning> warnings, EmailLoadOptions? options = null) =>
            Load(path, out warnings, options);

        /// <summary>Reads an EML or EMLX message from a stream, leaving it open, as <see cref="Load(Stream, EmailLoadOptions?)"/> does.</summary>
        public static Document LoadEml(Stream stream, EmailLoadOptions? options = null) => Load(stream, options);

        /// <summary>Reads an Outlook MSG file as a document: the header block, then the body. The same as <see cref="Load(string, EmailLoadOptions?)"/>.</summary>
        /// <exception cref="DocumentException">The file is not an Outlook item.</exception>
        /// <exception cref="DocumentLimitException">The item is past a limit of <see cref="EmailLoadOptions.Limits"/>.</exception>
        public static Document LoadMsg(string path, EmailLoadOptions? options = null) => Load(path, options);

        /// <summary>Reads an Outlook MSG file from a stream as a document, leaving the stream open.</summary>
        /// <exception cref="DocumentException">The stream does not hold an Outlook item.</exception>
        /// <exception cref="DocumentLimitException">The item is past a limit of <see cref="EmailLoadOptions.Limits"/>.</exception>
        public static Document LoadMsg(Stream stream, EmailLoadOptions? options = null) => Load(stream, options);
    }
}
