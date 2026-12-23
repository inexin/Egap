using System.IO.Compression;

namespace Egap.Pdf.Fuzz;

internal static partial class Targets
{
    /// <summary>The line that starts a part in the text form of an XPS package, followed by the part's name.</summary>
    private static ReadOnlySpan<byte> PartLine => "%%part "u8;

    /// <summary>
    /// An XPS package converted to PDF, which may fail only with a <see cref="PdfException"/>; the PDF written whole must open
    /// strictly with as many pages, each with its content. The input is the package itself, or its parts one after another,
    /// each after a line <c>%%part name</c>: those are zipped here without compression, so that a fuzzer changes markup
    /// instead of ZIP headers.
    /// </summary>
    private static void Xps(Stream input)
    {
        byte[] bytes = ReadAll(input);
        if (bytes.AsSpan().StartsWith(PartLine))
        {
            bytes = Zip(bytes);
        }

        PdfDocument pdf;
        try
        {
            pdf = PdfDocument.FromXps(bytes);
        }
        catch (PdfException)
        {
            return;
        }

        using (pdf)
        {
            using MemoryStream saved = new();
            pdf.Save(saved);
            using PdfDocument back = PdfDocument.Open(saved.ToArray(), new PdfReadOptions { Strict = true });
            Check(back.Pages.Count == pdf.Pages.Count, "the PDF of an XPS document reads back with its pages");
            foreach (PdfPage page in back.Pages)
            {
                _ = page.GetContent();
                _ = page.GetImages();
                _ = page.ExtractText();
            }
        }
    }

    /// <summary>A package of the parts in <paramref name="text"/>: at most 200, names at most 260 bytes.</summary>
    private static byte[] Zip(ReadOnlySpan<byte> text)
    {
        using MemoryStream bytes = new();
        using (ZipArchive zip = new(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            for (int count = 0; count < 200 && text.StartsWith(PartLine); count++)
            {
                text = text[PartLine.Length..];
                int end = text.IndexOf((byte)'\n');
                if (end is < 0 or > 260)
                {
                    break;
                }

                string name = System.Text.Encoding.UTF8.GetString(text[..end]);
                text = text[(end + 1)..];
                int next = text.IndexOf("\n%%part "u8);
                ReadOnlySpan<byte> part = next < 0 ? text : text[..next];
                text = next < 0 ? default : text[(next + 1)..];
                if (name.Length > 0)
                {
                    using Stream entry = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
                    entry.Write(part);
                }
            }
        }

        return bytes.ToArray();
    }
}
