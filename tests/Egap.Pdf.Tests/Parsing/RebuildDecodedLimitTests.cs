using System.IO.Compression;
using System.Text;

namespace Egap.Pdf.Tests.Parsing;

/// <summary>What rebuilding the cross-reference table may decode.</summary>
public sealed class RebuildDecodedLimitTests
{
    [Fact]
    public void ObjectStreamsThatEndInAnUnknownFilterCountToo()
    {
        using MemoryStream file = new();
        void Write(string text) => file.Write(Encoding.Latin1.GetBytes(text));
        using MemoryStream packed = new();
        using (ZLibStream zlib = new(packed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(new byte[90_000]);
        }

        Write("%PDF-1.7\n1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n2 0 obj\n<< /Type /Pages /Kids [] /Count 0 >>\nendobj\n");
        for (int number = 3; number < 13; number++)
        {
            Write($"{number} 0 obj\n<< /Type /ObjStm /N 1 /First 4 /Filter [/FlateDecode /Unknown] /Length {packed.Length} >>\nstream\n");
            file.Write(packed.ToArray());
            Write("\nendstream\nendobj\n");
        }

        Write("trailer\n<< /Root 1 0 R /Size 13 >>\n%%EOF\n");

        Assert.Throws<PdfLimitException>(() => PdfDocument.Open(file.ToArray(), new PdfReadOptions { MaxDecodedStreamBytes = 100_000 }));
    }

    [Fact]
    public void WhatEarlierFiltersProducedCountsToo()
    {
        using MemoryStream file = new();
        void Write(string text) => file.Write(Encoding.Latin1.GetBytes(text));
        using MemoryStream packed = new();
        using (ZLibStream zlib = new(packed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            // White space only, so the second filter makes nothing of it.
            zlib.Write(Encoding.Latin1.GetBytes(new string(' ', 90_000) + ">"));
        }

        Write("%PDF-1.7\n1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n2 0 obj\n<< /Type /Pages /Kids [] /Count 0 >>\nendobj\n");
        for (int number = 3; number < 13; number++)
        {
            Write($"{number} 0 obj\n<< /Type /ObjStm /N 1 /First 4 /Filter [/FlateDecode /ASCIIHexDecode] /Length {packed.Length} >>\nstream\n");
            file.Write(packed.ToArray());
            Write("\nendstream\nendobj\n");
        }

        Write("trailer\n<< /Root 1 0 R /Size 13 >>\n%%EOF\n");

        Assert.Throws<PdfLimitException>(() => PdfDocument.Open(file.ToArray(), new PdfReadOptions { MaxDecodedStreamBytes = 100_000 }));
    }
}
