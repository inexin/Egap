using Egap.Pdf.IO;

namespace Egap.Pdf.Tests;

public sealed class SignatureWarningCapTests
{
    [Fact]
    public void ABrokenSignatureIsKeptPastTheWarningCap()
    {
        WarningLog log = new(strict: false);
        for (int i = 0; i < WarningLog.MaxWarnings + 100; i++)
        {
            log.Add(PdfWarningCode.MalformedXref, "A row.");
        }

        log.Add(PdfWarningCode.SignatureInvalidated, "Broken.");

        PdfWarning[] warnings = log.ToArray();
        Assert.Equal(WarningLog.MaxWarnings + 2, warnings.Length);
        Assert.Single(warnings, w => w.Code == PdfWarningCode.TooManyWarnings);
        Assert.Equal(PdfWarningCode.SignatureInvalidated, warnings[^1].Code);
        Assert.True(log.IsFull);
    }
}
