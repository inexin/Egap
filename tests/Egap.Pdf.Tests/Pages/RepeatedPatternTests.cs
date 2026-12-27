using System.Globalization;
using System.IO.Compression;
using System.Text;

using static Egap.Pdf.Tests.Redaction.RedactionRemovalTests;

namespace Egap.Pdf.Tests.Pages;

/// <summary>That content read by many walkers is read at most twice, and what one walker reads is not kept.</summary>
public sealed class RepeatedPatternTests
{
    [Fact]
    public void APatternPaintedInManySpacesIsNotReadForEach()
    {
        // Two million bytes and no operator: what reading the pattern costs is its length alone.
        string padding = Flate(new string(' ', 2_000_000));
        string draws = string.Concat(Enumerable.Range(0, 100).Select(i => "1 0 0 1 1 0 cm /F Do "));
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /F 5 0 R >> >> >>",
            Stream(draws),
            Stream("/Pattern cs /P0 scn 0 0 10 10 re f", "/Type /XObject /Subtype /Form /BBox [0 0 595 842] /Resources << /Pattern << /P0 6 0 R >> >>"),
            Stream(padding, "/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 /Resources << >> /Filter /FlateDecode"));

        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Empty(pdf.Pages[0].GetImages());

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 40_000_000, allocated.ToString(CultureInfo.InvariantCulture));
    }

    [Fact]
    public void SharedContentIsKeptFromAStreamsSecondReading()
    {
        PdfStream stream = new();
        stream.SetDecodedBytes("0 0 1 1 re f"u8.ToArray());
        PdfContentWalker first = new();
        PdfContentWalker second = new() { SharedContent = first.SharedContent };
        PdfContentWalker third = new() { SharedContent = first.SharedContent };

        PdfContent once = first.ContentOf(stream);
        Assert.Null(first.SharedContent[stream]);
        PdfContent again = second.ContentOf(stream);

        Assert.NotSame(once, again);
        Assert.Same(again, third.ContentOf(stream));
    }

    /// <summary>The zlib bytes of a text, one character for each.</summary>
    private static string Flate(string text)
    {
        using MemoryStream output = new();
        using (ZLibStream zlib = new(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(Encoding.Latin1.GetBytes(text));
        }

        return Encoding.Latin1.GetString(output.ToArray());
    }
}
