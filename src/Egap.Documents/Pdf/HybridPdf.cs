using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;

using Egap.Documents.Docx;
using Egap.Pdf;

namespace Egap.Documents.Pdf;

/// <summary>When <see cref="PdfToDocument"/> uses a DOCX copy of the document that a hybrid PDF carries.</summary>
public enum EmbeddedSourceMode
{
    /// <summary>
    /// The default: the copy is used when it can be trusted (marked as the source, a DOCX, written by Egap, the pages as they
    /// were written and the PDF not saved again); otherwise the pages are analysed, with a warning saying why the copy was not used.
    /// </summary>
    Prefer,

    /// <summary>The pages are always analysed; a copy is left alone.</summary>
    Ignore,

    /// <summary>The copy must be used: a PDF without a trusted one throws.</summary>
    Require,
}

/// <summary>
/// Hybrid PDFs: a DOCX of the document attached as an associated file marked as its source (ISO 32000-2, 14.13), so the PDF
/// opens again as the editable document it was made from.
/// </summary>
internal static class HybridPdf
{
    public const string MimeType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";

    /// <summary>The key Egap puts in the file specification, so a copy someone else attached is not taken for Egap's.</summary>
    private const string Marker = "EgapSource";

    /// <summary>The key with a digest of the pages as they were when the copy was made (<see cref="Seal"/>).</summary>
    private const string PagesKey = "EgapPages";

    /// <summary>How deep forms in forms are followed by the digest of the pages.</summary>
    private const int MaxFormDepth = 32;

    /// <summary>Attaches a DOCX of <paramref name="document"/> to <paramref name="pdf"/> as its source.</summary>
    public static void Embed(PdfDocument pdf, Document document, PdfAConformance conformance)
    {
        if (conformance is PdfAConformance.PdfA1b or PdfAConformance.PdfA2b or PdfAConformance.PdfA2u or PdfAConformance.PdfA2a)
        {
            throw new ArgumentException($"{conformance} does not allow embedded files other than PDFs; a hybrid PDF needs PDF/A-3, PDF/A-4f or no PDF/A.", nameof(conformance));
        }

        using MemoryStream docx = new();
        DocxFormat.Save(document, docx);
        DateTimeOffset modified = document.Properties.Saved ?? document.Properties.Created ?? DateTimeOffset.UtcNow;
        string name = FileName(document);
        PdfAttachment attachment = pdf.Attachments.Add(name, docx.ToArray(), PdfAttachmentRelationship.Source, MimeType, "The editable document this PDF was made from", modified);
        attachment.FileSpecification[Marker] = PdfName.Get("DOCX");
    }

    /// <summary>
    /// Records what the pages hold in the attached source, once the PDF is complete, so a copy whose pages were changed, removed
    /// or added later (also before the first save) is not used.
    /// </summary>
    public static void Seal(PdfDocument pdf)
    {
        PdfAttachment copy = pdf.Attachments.First(a => a.FileSpecification.Get<PdfName>(Marker) is not null);
        copy.FileSpecification[PagesKey] = PdfString.FromBytes(PagesDigest(pdf), hex: true);
    }

    /// <summary>
    /// The document from <paramref name="pdf"/>'s embedded DOCX when <paramref name="mode"/> lets it be used and it can be
    /// trusted; null otherwise, with <paramref name="skipped"/> saying why a copy that was there was not used.
    /// </summary>
    public static Document? Open(PdfDocument pdf, EmbeddedSourceMode mode, out string? skipped)
    {
        skipped = null;
        if (mode == EmbeddedSourceMode.Ignore)
        {
            return null;
        }

        if (TryOpen(pdf, out string? why) is { } source)
        {
            return source;
        }

        if (mode == EmbeddedSourceMode.Require)
        {
            throw new DocumentException(why ?? "The PDF has no embedded source document.");
        }

        skipped = why;
        return null;
    }

    /// <summary>The embedded DOCX's document, or null with <paramref name="why"/> (null when there is no copy at all).</summary>
    private static Document? TryOpen(PdfDocument pdf, out string? why)
    {
        why = null;
        PdfAttachment? copy = pdf.Attachments.FirstOrDefault(a => a.FileSpecification.Get<PdfName>(Marker) is not null)
            ?? pdf.Attachments.FirstOrDefault(a => a.Relationship == "Source");
        if (copy is null)
        {
            return null;
        }

        if (copy.Relationship != "Source")
        {
            why = $"The attachment '{copy.Name}' is not marked as the PDF's source.";
        }
        else if (copy.MimeType != MimeType && !copy.FileName.EndsWith(".docx", StringComparison.OrdinalIgnoreCase))
        {
            why = $"The source '{copy.Name}' is not a DOCX file.";
        }
        else if (copy.FileSpecification.Get<PdfName>(Marker) is null)
        {
            why = $"The source '{copy.Name}' was not embedded by Egap, so it may not match the pages.";
        }
        else if (pdf.Revisions.Count > 1 || SavedAgain(pdf))
        {
            why = "The PDF was changed or signed after the source was embedded, so the source may not match the pages.";
        }
        else if (!PagesMatch(pdf, copy))
        {
            why = "The PDF's pages were changed or put together after the source was embedded, so the source may not match them.";
        }
        else if (copy.GetBytes() is not { } bytes || copy.VerifyChecksum() == false)
        {
            why = $"The source '{copy.Name}' cannot be read.";
        }
        else
        {
            try
            {
                return DocxFormat.Load(new MemoryStream(bytes));
            }
            catch (Exception e) when (e is DocumentException or InvalidDataException or IOException)
            {
                why = $"The source '{copy.Name}' is not a readable DOCX file: {e.Message}";
            }
        }

        return null;
    }

    /// <summary>
    /// Whether the file was saved again after it was made: a new file's identifier has two equal parts, and every later save
    /// keeps the first and replaces the second (ISO 32000-2, 14.4).
    /// </summary>
    private static bool SavedAgain(PdfDocument pdf)
    {
        return pdf.Trailer.Get<PdfArray>("ID") is { Count: 2 } id && id.Get<PdfString>(0) is { } first && id.Get<PdfString>(1) is { } second
            && !first.Bytes.SequenceEqual(second.Bytes);
    }

    /// <summary>
    /// Whether the pages are still the ones the copy was made with. A copy of Egap 2.4 or earlier has no record of them; it
    /// must still be listed among the document's associated files, which an import into another PDF does not keep.
    /// </summary>
    private static bool PagesMatch(PdfDocument pdf, PdfAttachment copy)
    {
        if (copy.FileSpecification.Get<PdfString>(PagesKey) is not { } recorded)
        {
            return pdf.Catalog.Get<PdfArray>("AF") is { } associated
                && Enumerable.Range(0, associated.Count).Any(i => ReferenceEquals(associated.Get(i), copy.FileSpecification));
        }

        try
        {
            return recorded.Bytes.SequenceEqual(PagesDigest(pdf));
        }
        catch (Exception e) when (e is PdfException or InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>
    /// A SHA-256 digest of the number of pages and of each page's boxes, rotation, content, pictures and forms, and form field
    /// values. Each stream and resource dictionary is read once however many pages share it.
    /// </summary>
    private static byte[] PagesDigest(PdfDocument pdf)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Dictionary<object, byte[]> seen = new(ReferenceEqualityComparer.Instance);
        Span<byte> number = stackalloc byte[8];
        void Number(double value, Span<byte> buffer)
        {
            BinaryPrimitives.WriteDoubleLittleEndian(buffer, value);
            hash.AppendData(buffer);
        }

        Number(pdf.Pages.Count, number);
        foreach (PdfPage page in pdf.Pages)
        {
            foreach (PdfRectangle box in (ReadOnlySpan<PdfRectangle>)[page.MediaBox, page.CropBox])
            {
                Number(box.Left, number);
                Number(box.Bottom, number);
                Number(box.Right, number);
                Number(box.Top, number);
            }

            Number(page.Rotate, number);
            PdfObject? contents = page.Dictionary.Get("Contents");
            if (contents is PdfArray parts)
            {
                for (int i = 0; i < parts.Count; i++)
                {
                    hash.AppendData(StreamDigest(parts.Get(i) as PdfStream, seen, 0));
                }
            }
            else
            {
                hash.AppendData(StreamDigest(contents as PdfStream, seen, 0));
            }

            hash.AppendData(XObjectsDigest(page.Resources, seen, 0));
            if (page.Dictionary.Get<PdfArray>("Annots") is { } annotations)
            {
                for (int i = 0; i < annotations.Count; i++)
                {
                    if (annotations.Get(i) is PdfDictionary widget && widget.Get<PdfName>("Subtype")?.Value == "Widget")
                    {
                        hash.AppendData(System.Text.Encoding.UTF8.GetBytes(FieldValue(widget)));
                    }
                }
            }
        }

        return hash.GetHashAndReset();
    }

    /// <summary>The digest of a stream's data and, for a form, of what it draws; empty for no stream.</summary>
    private static byte[] StreamDigest(PdfStream? stream, Dictionary<object, byte[]> seen, int depth)
    {
        if (stream is null || depth > MaxFormDepth)
        {
            return [];
        }

        if (seen.TryGetValue(stream, out byte[]? known))
        {
            return known;
        }

        // A form that draws itself ends here.
        seen[stream] = [];
        byte[] digest = DataDigest(stream);
        if (stream.Dictionary.Get<PdfDictionary>("Resources") is { } resources)
        {
            digest = SHA256.HashData([.. digest, .. XObjectsDigest(resources, seen, depth + 1)]);
        }

        seen[stream] = digest;
        return digest;
    }

    /// <summary>
    /// The SHA-256 digest of a stream's decoded data. Data that is only deflated, as Egap writes it, is inflated through a
    /// small buffer, so no decoded copy of it is made.
    /// </summary>
    private static byte[] DataDigest(PdfStream stream)
    {
        const long MaxInflated = 1L << 28;
        if (stream.Filters is [{ Value: "FlateDecode" }] && !stream.Dictionary.ContainsKey("DecodeParms"))
        {
            try
            {
                using ZLibStream inflated = new(new MemoryStream(stream.GetEncodedBytes(), writable: false), CompressionMode.Decompress);
                using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                Span<byte> buffer = stackalloc byte[4096];
                long total = 0;
                int read;
                while (total <= MaxInflated && (read = inflated.Read(buffer)) > 0)
                {
                    total += read;
                    hash.AppendData(buffer[..read]);
                }

                if (total <= MaxInflated)
                {
                    return hash.GetHashAndReset();
                }
            }
            catch (InvalidDataException)
            {
                // Damaged data is read the lenient way below.
            }
        }

        // Within the read limits, which the decoder keeps.
        return SHA256.HashData(stream.GetDecodedBytes());
    }

    private static byte[] XObjectsDigest(PdfDictionary? resources, Dictionary<object, byte[]> seen, int depth)
    {
        if (resources?.Get<PdfDictionary>("XObject") is not { } objects)
        {
            return [];
        }

        if (seen.TryGetValue(objects, out byte[]? known))
        {
            return known;
        }

        seen[objects] = [];
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (PdfName name in objects.Entries.Select(e => e.Key).OrderBy(k => k.Value, StringComparer.Ordinal))
        {
            hash.AppendData(System.Text.Encoding.UTF8.GetBytes(name.Value));
            hash.AppendData(StreamDigest(objects.Get(name.Value) as PdfStream, seen, depth));
        }

        byte[] digest = hash.GetHashAndReset();
        seen[objects] = digest;
        return digest;
    }

    /// <summary>A widget's field value, its own or the one of the field above it.</summary>
    private static string FieldValue(PdfDictionary widget)
    {
        PdfDictionary? field = widget;
        for (int depth = 0; field is not null && depth < MaxFormDepth; depth++)
        {
            switch (field.Get("V"))
            {
                case PdfString text:
                    return text.ToText();
                case PdfName name:
                    return name.Value;
            }

            field = field.Get<PdfDictionary>("Parent");
        }

        return "";
    }

    private static string FileName(Document document)
    {
        string? stem = document.FileName is { Length: > 0 } file ? Path.GetFileNameWithoutExtension(file) : document.Properties.Title;
        if (string.IsNullOrWhiteSpace(stem))
        {
            stem = "document";
        }

        foreach (char c in Path.GetInvalidFileNameChars())
        {
            stem = stem.Replace(c, '_');
        }

        return stem.Trim() + ".docx";
    }
}
