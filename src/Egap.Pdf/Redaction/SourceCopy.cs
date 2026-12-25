using Egap.Pdf.PdfA;

namespace Egap.Pdf.Redaction;

/// <summary>
/// The copy of its source document that a hybrid PDF from Egap.Documents carries: an attached file whose file specification
/// is marked <c>/EgapSource</c>. It was made from the document before any redaction, so redaction takes it out.
/// </summary>
internal static class SourceCopy
{
    private const string Marker = "EgapSource";

    /// <summary>
    /// Takes the source copy out of the attachments and the catalog's associated files. Its file specification loses its
    /// data as well, so whatever else names the specification keeps no copy alive. Other attachments stay.
    /// </summary>
    public static void Remove(PdfDocument document)
    {
        bool removed = false;
        foreach (PdfAttachment attachment in document.Attachments.Where(a => a.FileSpecification.ContainsKey(Marker)).ToList())
        {
            attachment.FileSpecification.Remove("EF");
            removed |= document.Attachments.Remove(attachment.Name);
        }

        // One listed among the associated files alone.
        if (document.Catalog.Get<PdfArray>("AF") is PdfArray associated)
        {
            for (int i = associated.Count - 1; i >= 0; i--)
            {
                if (associated.Get(i) is PdfDictionary specification && specification.ContainsKey(Marker))
                {
                    specification.Remove("EF");
                    associated.RemoveAt(i);
                    removed = true;
                }
            }
        }

        // PDF/A-4f asks for an attachment; without one the file is PDF/A-4.
        if (removed && document.Attachments.Count == 0 && (document.WriterConformance == PdfAConformance.PdfA4f || PdfAWriter.Read(document) == PdfAConformance.PdfA4f))
        {
            document.Metadata.SetPdfAId(4, null, "2020");
            if (document.WriterConformance == PdfAConformance.PdfA4f)
            {
                document.WriterConformance = PdfAConformance.PdfA4;
            }
        }
    }
}
