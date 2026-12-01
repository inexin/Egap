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
    }
}
