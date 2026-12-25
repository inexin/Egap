using System.Globalization;
using System.Text;

namespace Egap.Pdf.Tests.Signatures;

/// <summary>Where the last revision ends, and that finding revisions costs no more than reading the file.</summary>
public sealed class RevisionBoundsTests
{
    private const string Object = "4 0 obj\n<< /Length 3 >>\nstream\nq Q\nendstream\nendobj\n";

    [Theory]
    [InlineData(Object)]
    [InlineData("% appended\n")]
    public void BytesAfterTheLastEofAreARevisionOfTheirOwn(string appended)
    {
        byte[] signed = SignedFiles.Signed();
        using PdfDocument pdf = PdfDocument.Open((byte[])[.. signed, .. Encoding.ASCII.GetBytes(appended)]);

        PdfSignature signature = Assert.Single(pdf.Signatures);
        Assert.False(signature.CoversWholeFile);
        Assert.Equal(PdfByteRangeIssues.None, signature.ByteRangeIssues & PdfByteRangeIssues.NotAtRevisionEnd);
        Assert.Equal(signed.Length, signature.Revision!.Length);
        Assert.Equal(signed.Length + appended.Length, pdf.Revisions[^1].Length);
    }

    [Fact]
    public void AnObjectAppendedWithoutEofIsJudged()
    {
        byte[] signed = SignedFiles.Signed();
        using PdfDocument pdf = PdfDocument.Open((byte[])[.. signed, .. Encoding.ASCII.GetBytes(Object.Replace("q Q", "Q q", StringComparison.Ordinal))]);

        PdfSignatureReport report = Assert.Single(pdf.Signatures).Verify();
        Assert.Equal(PdfVerdict.Invalid, report.ChangesSince);
    }

    [Fact]
    public void WhiteSpaceAfterTheLastEofIsNoRevision()
    {
        byte[] signed = SignedFiles.Signed();
        using PdfDocument pdf = PdfDocument.Open((byte[])[.. signed, .. " \r\n\0\0\t\n"u8]);

        Assert.True(Assert.Single(pdf.Signatures).CoversWholeFile);
    }

    [Fact]
    public void SectionsNoStartxrefNamesAreLookedUpOnce()
    {
        // Twenty empty sections chained by /Prev, only the newest named, then a stream full of the keyword.
        StringBuilder file = new(Encoding.Latin1.GetString(SignedFiles.Base));
        long previous = SignedFiles.LastStartXref(SignedFiles.Base);
        for (int i = 0; i < 20; i++)
        {
            long at = file.Length;
            file.Append(CultureInfo.InvariantCulture, $"xref\n0 0\ntrailer\n<< /Size 10 /Root 1 0 R /Prev {previous} >>\n");
            previous = at;
        }

        for (int i = 0; i < 500; i++)
        {
            file.Append("startxref 7\n");
        }

        file.Append(CultureInfo.InvariantCulture, $"startxref\n{previous}\n%%EOF\n");
        using PdfDocument pdf = PdfDocument.Open(Encoding.Latin1.GetBytes(file.ToString()));

        long before = GC.GetAllocatedBytesForCurrentThread();
        int count = pdf.Revisions.Count;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(2, count);
        Assert.InRange(allocated, 0, 4 * 1024 * 1024);
    }
}
